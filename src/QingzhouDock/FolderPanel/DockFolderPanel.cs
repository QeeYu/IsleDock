using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using QingzhouDock.Configuration;
using QingzhouDock.Services;
using QingzhouDock.Shell;

[assembly: InternalsVisibleTo("FolderPanelChecks")]

namespace QingzhouDock.FolderPanel;

internal sealed partial class DockFolderPanel : IFolderPanel
{
    private const int PersistentSearchThreshold = 8;
    private static readonly TimeSpan ReadProgressDelay = TimeSpan.FromMilliseconds(230);
    private readonly FolderPanelContext context;
    private readonly bool attachToDesktop;
    private readonly DockFolderPanel? parentPane;
    private readonly List<Level> path = [];
    private FolderPanelWindow? window;
    private FolderPanelWindow? standbyWindow;
    private Level? windowLevel;
    private DockFolderRequest? current;
    private ScreenPixelPoint? openingOrigin;
    private FolderPanelPlacement? placement;
    private CancellationTokenSource? reading;
    private MenuSession? menu;
    private InlineMenuRequest? inlineMenu;
    private WindowsShellFileActions? fileActions;
    private PanelOutsideClickObserver? outsideObserver;
    private long readGeneration;
    private long? visibleProgressGeneration;
    private static long menuGeneration;
    private DockFolderPanel? sidePane;
    private long sideGeneration;
    private bool sideWasOpen;
    private bool switchingSide;
    private long highestGeneration;
    private bool hasGeneration;
    private bool settingSearch;
    private bool breadcrumbMenu;
    private bool keepAcrossActivation;
    private bool pendingKeyboardFocus;
    private bool restoringKeyboardFocus;
    private bool replacing;
    private bool deferredOpeningLayout;
    private DispatcherTimer? heldLeaveTimer;
    private long? pointerOutsideSince;
    private ScreenPixelPoint? navigationPointer;
    private long? navigationStarted;
    private bool disposed;
    private double configuredIconSize;
    private double configuredItemSpacing;
    private double configuredDockGap;
    private double configuredWidthPercent;
    private double configuredMaxHeightPercent;
    private DockTheme? renderedTheme;

    internal DockFolderPanel(FolderPanelContext context, bool attachToDesktop = true, DockFolderPanel? parentPane = null)
    {
        this.context = context;
        this.attachToDesktop = attachToDesktop;
        this.parentPane = parentPane;
    }

    internal void ScheduleWarmUp() => Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
    {
        if (disposed || window is not null || parentPane is { State.IsOpen: false })
            return;
        var panel = EnsureWindow();
        ApplyTheme(panel, context.Configuration.Effective.Layout.Theme);
        panel.WarmUp();
    }));

    public FolderPanelState State { get; private set; } = new(0, false, false, false);
    public event EventHandler? StateChanged;

    private Level? CurrentLevel => path.Count > 0 ? path[^1] : null;
    private DockFolderPanel Group => parentPane ?? this;
    private bool HasKeyboard => window is { IsActive: true } or { IsKeyboardFocusWithin: true };
    private bool HasOwnMenu => menu is not null || breadcrumbMenu || inlineMenu is not null;
    private bool UseDesktopLayer => attachToDesktop && current?.ExplicitClick != true;
    internal DockFolderPanel? VisibleSidePane => sidePane is { State.IsOpen: true } ? sidePane : null;
    internal ScreenPixelRect? Bounds => placement?.Bounds;

    public void Open(DockFolderRequest request) => OpenPane(request, null);

    private void OpenPane(DockFolderRequest request, ShellSourceIdentity? rootIdentity, ScreenPixelPoint? sourcePoint = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (current is { } shown && request.Generation == shown.Generation && request.Item.Id == shown.Item.Id)
        {
            if (request.ExplicitClick && !shown.ExplicitClick && !BringToForeground())
                return;
            UpdateAnchor(request.Generation, request.Anchor);
            if (request.Activity == DockFolderActivity.Held && shown.Activity == DockFolderActivity.Preview)
                PromoteToHeld();
            else if (request.ExplicitClick && !shown.ExplicitClick && current is not null)
                RestoreKeyboardFocus();
            return;
        }
        if (hasGeneration && request.Generation <= highestGeneration)
            return;
        if (request.Item.Kind != DockItemKind.Folder || request.Item.Source.Path is not { Length: > 0 } directory)
            return;

        highestGeneration = request.Generation;
        hasGeneration = true;
        var displayed = window is { IsVisible: true } ? placement : null;
        replacing = true;
        try { StopCurrent(); }
        finally { replacing = false; }
        current = request;
        var panel = EnsureWindow();
        var layout = context.Configuration.Effective.Layout;
        ApplyTheme(panel, layout.Theme);
        configuredIconSize = layout.FolderPanelIconSize;
        configuredItemSpacing = layout.FolderPanelIconSpacing;
        configuredDockGap = layout.FolderPanelGap;
        configuredWidthPercent = layout.FolderPanelWidthPercent;
        configuredMaxHeightPercent = layout.FolderPanelMaxHeightPercent;
        var identity = rootIdentity ?? ShellIdentity.FromPath(directory);
        var level = new Level(identity, request.Item.DisplayName, request.Item.FolderOpenMode);
        path.Add(level);
        BeginLevelTransition(sourcePoint);
        if (displayed is { } previous)
        {
            placement = previous;
        }
        if (parentPane is null)
            StartOutsideClickObserver();
        ReportState();
        if (CurrentLevel == level)
            StartRead(level);
    }

    private bool ShowOpening()
    {
        var panel = window!;
        if (panel.IsVisible)
            return true;
        if (current is not { } request || placement is not { } frame)
            return false;

        var previous = standbyWindow is { IsVisible: true } ? standbyWindow : null;
        if (!panel.MoveTo(frame, UseDesktopLayer))
        {
            Close(request.Generation);
            return false;
        }
        panel.SetHeld(false, UseDesktopLayer);
        panel.PrepareOpening(frame, request.Anchor.Bounds, openingOrigin, context.Configuration.Effective.Behavior,
            sidePane: parentPane is not null, switching: previous is not null);
        panel.Show();
        if (!panel.ConfirmShownPosition(frame, raise: request.ExplicitClick))
        {
            Close(request.Generation);
            return false;
        }
        if (previous is null)
        {
            if (request.Activity == DockFolderActivity.Held)
                FocusNewPanel();
            panel.RevealOpening();
        }
        else
        {
            panel.RevealOpening(() =>
            {
                if (standbyWindow != previous || window != panel)
                    return;
                if (!deferredOpeningLayout && current is { Activity: DockFolderActivity.Held } held && held.Generation == request.Generation)
                    FocusNewPanel();
                HideStandby();
                ReportState();
            });
        }
        ReportState();
        return current?.Generation == request.Generation;
    }

    private bool BringToForeground()
    {
        if (current is not { } shown)
            return false;
        current = shown with { ExplicitClick = true };
        if (!window!.IsVisible || deferredOpeningLayout)
            return true;
        if (placement is { } frame && window.MoveTo(frame, UseDesktopLayer, raise: true) &&
            (VisibleSidePane is not { } child || child.BringToForeground()))
        {
            window.SetHeld(shown.Activity == DockFolderActivity.Held, UseDesktopLayer, focus: false);
            return true;
        }

        Close(shown.Generation);
        return false;
    }

    public void UpdateAnchor(long generation, DockAnchor anchor)
    {
        if (current is { } open && open.Generation == generation && open.Item.Id == anchor.ItemId && open.Anchor != anchor)
        {
            current = open with { Anchor = anchor };
            if (!deferredOpeningLayout)
                Reposition(anchorOnly: true);
        }
    }

    public void Close(long generation)
    {
        if (current is not { } open || open.Generation != generation)
            return;
        var parentRestoringFocus = parentPane?.restoringKeyboardFocus == true;
        if (parentPane is not null)
            parentPane.restoringKeyboardFocus = true;
        try
        {
            // Hiding a focused side pane can return focus to its previous parent tile before selection is restored.
            StopCurrent();
            window!.HidePanel();
            window.Viewport.Reset();
            HideStandby();
            ReportState();
        }
        finally
        {
            if (parentPane is not null)
                parentPane.restoringKeyboardFocus = parentRestoringFocus;
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        if (current is { } open)
            Close(open.Generation);
        sidePane?.Dispose();
        fileActions?.Dispose();
        if (window is not null)
        {
            context.Configuration.EffectiveChanged -= ConfigurationChanged;
            SystemParameters.StaticPropertyChanged -= SystemParametersChanged;
            Microsoft.Win32.SystemEvents.UserPreferenceChanged -= UserPreferenceChanged;
            window.Close();
        }
        var standby = standbyWindow;
        standbyWindow = null;
        standby?.Close();
    }

    private FolderPanelWindow EnsureWindow()
    {
        if (window is not null)
            return window;
        window = CreateWindow();
        context.Configuration.EffectiveChanged += ConfigurationChanged;
        SystemParameters.StaticPropertyChanged += SystemParametersChanged;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += UserPreferenceChanged;
        return window;
    }

    private FolderPanelWindow CreateWindow()
    {
        var panel = new FolderPanelWindow(context.Icons);
        if (parentPane is not null)
            panel.Title = "泊屿 Dock 子文件夹";
        panel.MouseEnter += (_, _) => ReportState();
        panel.MouseLeave += (_, _) => ReportState();
        panel.Closing += (_, e) =>
        {
            if (!disposed && current is { } open)
            {
                e.Cancel = true;
                panel.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => Close(open.Generation)));
            }
        };
        panel.Closed += (_, _) =>
        {
            if (standbyWindow == panel)
                standbyWindow = null;
            if (window != panel)
                return;
            context.Configuration.EffectiveChanged -= ConfigurationChanged;
            SystemParameters.StaticPropertyChanged -= SystemParametersChanged;
            Microsoft.Win32.SystemEvents.UserPreferenceChanged -= UserPreferenceChanged;
            StopCurrent();
            HideStandby();
            window = null;
            renderedTheme = null;
            ReportState();
        };
        void CheckDeactivated() => panel.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (window == panel)
                HandleDeactivated();
        }));
        panel.Deactivated += (_, _) => CheckDeactivated();
        panel.IsKeyboardFocusWithinChanged += (_, e) =>
        {
            if (UseDesktopLayer && e.NewValue is false)
                CheckDeactivated();
        };
        panel.PreviewMouseDown += (_, e) =>
        {
            var otherPane = parentPane ?? sidePane;
            if (otherPane?.DismissMenusForPointer() == true ||
                (menu is not null || breadcrumbMenu && !panel.IsPointerOverBreadcrumbMenu ||
                    inlineMenu is not null && !panel.IsPointerOverFileMenu) && DismissMenusForPointer())
            {
                e.Handled = true;
                return;
            }
            Group.keepAcrossActivation = false;
            PromoteToHeld();
            // A folder tile decides whether to toggle or replace the side pane when it activates.
            if (sidePane?.current is { } side && e.ChangedButton == MouseButton.Left &&
                !FolderViewport.IsFolderTileInput(e.OriginalSource))
                sidePane.Close(side.Generation);
            if (e.ChangedButton == MouseButton.XButton1)
            {
                e.Handled = true;
                Back();
            }
        };
        panel.PreviewKeyDown += (sender, e) => { if (window == panel) KeyDown(sender, e); };
        panel.PreviewTextInput += (sender, e) => { if (window == panel) TypeToFilter(sender, e); };
        panel.Search.TextChanged += (_, _) => { if (window == panel && !deferredOpeningLayout) FilterChanged(); };
        panel.BackRequested += Back;
        panel.OpeningFinished += () => sidePane?.ScheduleWarmUp();
        panel.BreadcrumbRequested += NavigateBack;
        panel.OrderRequested += mode => { if (window == panel) _ = SaveOrderAsync(mode); };
        panel.EditOrderRequested += BeginArrangement;
        panel.ArrangementFinished += () => _ = FinishArrangementAsync();
        panel.ArrangementCanceled += EndArrangement;
        panel.Viewport.ReorderRequested += (source, before) => _ = SaveOrderAsync(FolderSortMode.Manual, source, before);
        panel.ExplorerRequested += OpenExplorer;
        panel.SearchRequested += () => ShowSearch(selectAll: false);
        panel.RetryRequested += Retry;
        panel.BreadcrumbMenuChanged += opened => { breadcrumbMenu = opened; ReportState(); };
        panel.FileMenuDismissRequested += () => DismissFileMenu(restoreFocus: true);
        panel.FileCommandRequested += command => _ = RunFileCommandAsync(command);
        panel.Viewport.Invoked += Invoke;
        panel.Viewport.ItemFocused += entry =>
        {
            if (window == panel && !deferredOpeningLayout && !restoringKeyboardFocus &&
                CurrentLevel is { } level && current is { Activity: DockFolderActivity.Held })
                Select(level, entry);
        };
        panel.Viewport.MenuRequested += (entry, point) => _ = OpenMenuAsync(entry, point);
        panel.Viewport.GestureEnded += SettlePendingSort;
        panel.Viewport.SlotsReady += () => panel.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (window == panel && !deferredOpeningLayout && CurrentLevel is { } ready)
                MarkFirstItem(ready);
        }));
        return panel;
    }

    private void ConfigurationChanged(object? sender, EventArgs e)
    {
        if (window is not { } panel || CurrentLevel is not { } level)
            return;
        RefreshHeldLeaveTracking();
        if (context.Configuration.Effective.Behavior.FolderOpeningAnimationReduced)
            panel.DisableOpeningMotion();
        var layout = context.Configuration.Effective.Layout;
        ApplyTheme(panel, layout.Theme);
        var gapChanged = parentPane is null && configuredDockGap != layout.FolderPanelGap;
        if (configuredIconSize == layout.FolderPanelIconSize && configuredItemSpacing == layout.FolderPanelIconSpacing &&
            configuredWidthPercent == layout.FolderPanelWidthPercent && configuredMaxHeightPercent == layout.FolderPanelMaxHeightPercent && !gapChanged)
            return;
        configuredIconSize = layout.FolderPanelIconSize;
        configuredItemSpacing = layout.FolderPanelIconSpacing;
        configuredDockGap = layout.FolderPanelGap;
        configuredWidthPercent = layout.FolderPanelWidthPercent;
        configuredMaxHeightPercent = layout.FolderPanelMaxHeightPercent;
        if (deferredOpeningLayout)
            return;
        var scroll = panel.Viewport.ReadAnchor();
        var hadFocus = panel.Viewport.HasTileFocus;
        panel.Viewport.PauseRendering();
        try
        {
            if (Reposition())
            {
                RestoreScroll(level, scroll);
                panel.UpdateLayout();
            }
        }
        finally { panel.Viewport.ResumeRendering(); }
        if (hadFocus)
            FocusSelection(ensureVisible: false);
    }

    private void SystemParametersChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation) && !SystemParameters.ClientAreaAnimation)
            window?.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => window?.DisableOpeningMotion()));
        if (e.PropertyName is nameof(SystemParameters.HighContrast) or nameof(SystemParameters.WindowGlassColor))
            ScheduleThemeUpdate();
    }

    private void UserPreferenceChanged(object? sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        if (e.Category is Microsoft.Win32.UserPreferenceCategory.General or Microsoft.Win32.UserPreferenceCategory.Color or
            Microsoft.Win32.UserPreferenceCategory.VisualStyle or Microsoft.Win32.UserPreferenceCategory.Accessibility)
            ScheduleThemeUpdate();
    }

    private void ApplyTheme(FolderPanelWindow panel, DockTheme theme)
    {
        if (renderedTheme == theme)
            return;
        renderedTheme = theme;
        panel.ApplyPalette(theme);
    }

    private void ScheduleThemeUpdate() => window?.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
    {
        if (!disposed && renderedTheme is { } theme)
            window?.ApplyPalette(theme);
    }));

    private void PromoteToHeld()
    {
        if (current is not { Activity: DockFolderActivity.Preview } preview)
            return;
        current = preview with { Activity = DockFolderActivity.Held };
        RestoreKeyboardFocus();
        ReportState();
    }

    private void FocusNewPanel()
    {
        var wasRestoringFocus = restoringKeyboardFocus;
        restoringKeyboardFocus = true;
        try
        {
            var panel = window!;
            pendingKeyboardFocus = (panel.SetHeld(true, UseDesktopLayer) || !UseDesktopLayer) && !panel.FocusPanel();
            if (CurrentLevel is { RestoreFocusOnOpening: true } level)
            {
                level.RestoreFocusOnOpening = false;
                FocusSelection(ensureVisible: false);
            }
        }
        finally { restoringKeyboardFocus = wasRestoringFocus; }
    }

    private void HandleDeactivated()
    {
        if (parentPane is not null)
        {
            parentPane.HandleDeactivated();
            return;
        }
        if (current is not { Activity: DockFolderActivity.Held } shown || window?.IsVisible != true ||
            IsPresentingLevel || VisibleSidePane?.IsPresentingLevel == true ||
            navigationStarted is { } timestamp && Stopwatch.GetElapsedTime(timestamp) < TimeSpan.FromMilliseconds(250) ||
            HasKeyboard || sidePane?.HasKeyboard == true || State.IsMenuOpen || orderSavePending || sidePane?.orderSavePending == true)
            return;
        if (!keepAcrossActivation)
            Close(shown.Generation);
    }

    private void StartOutsideClickObserver()
    {
        if (outsideObserver is not null || current is not { } shown || window is null)
            return;
        outsideObserver = new(IsGroupInput, target =>
        {
            if (current?.Generation == shown.Generation)
                HandlePointerDown(target);
        });
    }

    internal void HandlePointerDown(nint target)
    {
        if (current is not { } shown || window is null)
            return;
        var child = VisibleSidePane;
        if (IsGroupInput(target))
            return;
        if (PanelNative.IsInputFor(target, shown.OwnerHwnd))
        {
            DismissMenusForPointer();
            child?.DismissMenusForPointer();
            return;
        }
        Close(shown.Generation);
    }

    private bool IsGroupInput(nint target)
    {
        var child = VisibleSidePane;
        return IsWindowInput(target) || child?.IsWindowInput(target) == true ||
            (menu?.IsExtended == true || child?.menu?.IsExtended == true) && PanelNative.IsNativeMenuInput(target);
    }

    private bool IsWindowInput(nint target) => standbyWindow is { IsVisible: true } previous && PanelNative.IsInputFor(target, previous.Handle) ||
        window is { IsVisible: true } panel &&
        (PanelNative.IsInputFor(target, panel.Handle) || panel.IsFileMenuInput(target) ||
            menu is not null && PanelNative.IsOwnedBy(target, panel.Handle));

    private void StopOutsideClickObserver()
    {
        outsideObserver?.Dispose();
        outsideObserver = null;
    }

    private void RefreshHeldLeaveTracking()
    {
        if (parentPane is not null)
            return;
        if (current is not { Activity: DockFolderActivity.Held } || State.IsMenuOpen ||
            !context.Configuration.Effective.Behavior.AutoCloseHeldFoldersOnPointerLeave || IsArranging || sidePane?.IsArranging == true)
        {
            StopHeldLeaveTracking();
            return;
        }

        if (heldLeaveTimer is null)
        {
            heldLeaveTimer = new(DispatcherPriority.Background, window!.Dispatcher) { Interval = TimeSpan.FromMilliseconds(35) };
            heldLeaveTimer.Tick += (_, _) =>
            {
                if (PanelNative.CursorPosition() is { } cursor)
                    UpdateHeldPointer(cursor, PanelNative.HitWindow(cursor), PanelNative.IsPointerButtonDown(), Stopwatch.GetTimestamp());
            };
        }
        heldLeaveTimer.Start();
    }

    private void StopHeldLeaveTracking()
    {
        heldLeaveTimer?.Stop();
        pointerOutsideSince = null;
    }

    internal void UpdateHeldPointer(ScreenPixelPoint cursor, nint target, bool buttonDown, long timestamp)
    {
        var behavior = context.Configuration.Effective.Behavior;
        if (parentPane is not null || current is not { Activity: DockFolderActivity.Held } shown ||
            !behavior.AutoCloseHeldFoldersOnPointerLeave)
            return;

        var child = VisibleSidePane;
        if (IsArranging || child?.IsArranging == true || IsPresentingLevel || child?.IsPresentingLevel == true)
        {
            pointerOutsideSince = null;
            return;
        }
        if (navigationPointer is { } point &&
            (Math.Abs(cursor.X - (long)point.X) >= 5 || Math.Abs(cursor.Y - (long)point.Y) >= 5))
            navigationPointer = null;

        if (State.IsMenuOpen || buttonDown || IsWindowInput(target) || child?.IsWindowInput(target) == true ||
            PanelNative.IsInputFor(target, shown.OwnerHwnd) || IsInPanelGap(cursor, shown.Anchor.Bounds, child?.Bounds))
        {
            pointerOutsideSince = null;
            return;
        }

        if (navigationPointer is not null)
            return;

        pointerOutsideSince ??= timestamp;
        if (Stopwatch.GetElapsedTime(pointerOutsideSince.Value, timestamp).TotalMilliseconds >= behavior.FolderLeaveDelayMs)
            Close(shown.Generation);
    }

    private bool IsInPanelGap(ScreenPixelPoint cursor, ScreenPixelRect anchor, ScreenPixelRect? child)
    {
        if (placement is not { } frame)
            return false;
        var margin = (int)Math.Ceiling(FolderPanelPlacement.FrameMargin * frame.Scale);
        return IsBetween(cursor, anchor, frame.Bounds, margin) ||
            child is { } beside && IsBetween(cursor, frame.Bounds, beside, 2 * margin);
    }

    private static bool IsBetween(ScreenPixelPoint point, ScreenPixelRect first, ScreenPixelRect second, int margin)
    {
        static bool Along(int value, int firstStart, int firstEnd, int secondStart, int secondEnd, int padding) =>
            firstEnd <= secondStart && value >= firstEnd - padding && value < secondStart + padding ||
            secondEnd <= firstStart && value >= secondEnd - padding && value < firstStart + padding;

        return point.X >= Math.Max(first.Left, second.Left) && point.X < Math.Min(first.Right, second.Right) &&
                Along(point.Y, first.Top, first.Bottom, second.Top, second.Bottom, margin) ||
            point.Y >= Math.Max(first.Top, second.Top) && point.Y < Math.Min(first.Bottom, second.Bottom) &&
                Along(point.X, first.Left, first.Right, second.Left, second.Right, margin);
    }

    private void StopCurrent()
    {
        current = null;
        windowLevel = null;
        navigationPointer = null;
        navigationStarted = null;
        StopWatchingDirectory();
        EndArrangement();
        openingOrigin = null;
        StopHeldLeaveTracking();
        placement = null;
        if (sidePane?.current is { } child)
            sidePane.Close(child.Generation);
        StopRead();
        CancelMenu();
        ClearInlineMenu();
        window?.CloseBreadcrumbMenu();
        if (window is not null)
            window.IsHitTestVisible = true;
        deferredOpeningLayout = false;
        path.Clear();
        StopOutsideClickObserver();
        breadcrumbMenu = false;
        pendingKeyboardFocus = false;
        keepAcrossActivation = false;
    }

    private void ReportState()
    {
        if (replacing)
            return;
        var next = current is { } active
            ? State with { Generation = active.Generation, IsOpen = true,
                IsPointerInside = window!.IsMouseOver || sidePane?.State.IsPointerInside == true,
                IsMenuOpen = HasOwnMenu || IsArranging || sidePane?.State.IsMenuOpen == true, Activity = active.Activity }
            : State with { Generation = highestGeneration, IsOpen = false, IsPointerInside = false, IsMenuOpen = false, Activity = null };
        if (State != next)
        {
            State = next;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
        RefreshHeldLeaveTracking();
    }

    private void BeginLevelTransition(ScreenPixelPoint? sourcePoint = null)
    {
        StopWatchingDirectory();
        EndArrangement();
        ProtectNavigationInput();
        openingOrigin = sourcePoint;
        deferredOpeningLayout = true;
        // Leave the previously composed content and bounds intact until the next level can paint at its final size.
        if (window is { IsVisible: true } previous)
            previous.IsHitTestVisible = false;
    }

    private void ProtectNavigationInput()
    {
        var group = Group;
        group.navigationPointer = PanelNative.CursorPosition();
        group.navigationStarted = Stopwatch.GetTimestamp();
        group.pointerOutsideSince = null;
    }

    private void ShowLevelPath(Level level)
    {
        window!.SetPath(path.Select(frame => frame.Title).ToArray(), showBackAtRoot: parentPane is not null);
        window.SortMode = ArrangementFor(level)?.Mode ?? FolderSortMode.FoldersFirst;
        settingSearch = true;
        window.Search.Text = level.Filter;
        settingSearch = false;
    }

    private bool CommitOpeningLayout(Level level)
    {
        if (!deferredOpeningLayout)
            return false;
        deferredOpeningLayout = false;
        if (window is { IsVisible: true } previous)
        {
            // Paint the new size on a separate reusable surface while the old pixels remain on screen.
            if (standbyWindow is { IsVisible: true })
                previous.HidePanel(); // A newer request superseded an unpublished frame.
            else
            {
                window = standbyWindow ?? CreateWindow();
                standbyWindow = previous;
                renderedTheme = null;
                ApplyTheme(window, context.Configuration.Effective.Layout.Theme);
            }
        }
        window!.Viewport.Reset();
        windowLevel = level;
        ShowLevelPath(level);
        window.IsHitTestVisible = true;
        return true;
    }

    private void HideStandby()
    {
        if (standbyWindow is not { IsVisible: true } previous)
            return;
        previous.HidePanel();
        previous.Viewport.Reset();
    }

    private bool Reposition(bool anchorOnly = false, bool keepFrame = false)
    {
        if (current is not { } request || CurrentLevel is not { } level)
            return false;
        var (area, scale) = PanelNative.GetMonitor(request.Anchor, request.OwnerHwnd);
        var searchVisible = level.SearchRequested || level.Filter.Length > 0 ||
            (level.HasPublishedItems && level.Entries.Count > PersistentSearchThreshold);
        var panel = window!;
        if (!anchorOnly)
        {
            panel.SetSearchVisible(searchVisible);
            PresentLevel(level, refreshPlacement: false);
        }
        var calculated = keepFrame && placement is { } retained ? retained : FolderPanelPlacement.Calculate(request.Anchor, area, scale,
            level.HasPublishedItems ? level.Entries.Count : 0, level.IsList, configuredIconSize,
            sidePane: parentPane is not null, searchVisible: searchVisible, preferredSpacing: configuredItemSpacing,
            statusVisible: panel.IsStatusVisible, dockGap: configuredDockGap,
            widthPercent: configuredWidthPercent, maxHeightPercent: configuredMaxHeightPercent);
        var viewportChanged = placement is not { } previous || previous with { Bounds = calculated.Bounds } != calculated;
        var scroll = anchorOnly && viewportChanged ? panel.Viewport.ReadAnchor() : null;
        if (!anchorOnly || viewportChanged)
        {
            (double Width, double Height)? initialViewport = panel.HasOpened ? null :
                calculated.InitialViewport(level.Matches.Count, searchVisible, panel.IsStatusVisible);
            panel.Viewport.SetModel(level.Matches, level.Labels, calculated, level.IsList, level.ViewGeneration, level.Selection, initialViewport);
        }
        if (placement != calculated)
        {
            if (panel.IsOpeningAnimated && placement is { } opening &&
                (opening.Width != calculated.Width || opening.Height != calculated.Height || opening.Scale != calculated.Scale ||
                    opening.RevealFrom != calculated.RevealFrom))
                panel.StopOpeningAnimation();
            if (panel.IsVisible && placement?.Bounds != calculated.Bounds && !panel.MoveTo(calculated, UseDesktopLayer))
            {
                Close(request.Generation);
                return false;
            }
            placement = calculated;
            if (scroll is not null)
                RestoreScroll(level, scroll);
            if (sidePane?.current is { } child)
                sidePane.UpdateAnchor(child.Generation, SideAnchor(child.Item.Id));
        }
        return true;
    }

    private void StartRead(Level level, bool preserveView = false)
    {
        StopRead();
        var cancellation = new CancellationTokenSource();
        reading = cancellation;
        var generation = ++readGeneration;
        level.Prepared = null;
        if (!preserveView)
        {
            level.ViewGeneration = generation;
            level.Status = DirectoryBatchStatus.Items;
            level.Started = Stopwatch.GetTimestamp();
            level.LastProgressUpdate = level.Started;
            level.FirstItemMs = null;
            level.CompleteMs = null;
            PresentLevel(level);
            // During a switch, keep the previous visual until the new contents or final status are ready.
            if (!deferredOpeningLayout || !window!.IsVisible)
                _ = ShowProgressAfterDelayAsync(level, generation, cancellation.Token);
        }
        _ = ReadAsync(level, generation, preserveView, cancellation.Token);
    }

    private async Task ShowProgressAfterDelayAsync(Level level, long generation, CancellationToken token)
    {
        try
        {
            await Task.Delay(ReadProgressDelay, token);
            if (!token.IsCancellationRequested && CurrentLevel == level && generation == readGeneration && level.Status == DirectoryBatchStatus.Items)
            {
                visibleProgressGeneration = generation;
                PresentLevel(level);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void StopRead()
    {
        reading?.Cancel();
        reading?.Dispose();
        reading = null;
    }

    private async Task ReadAsync(Level level, long generation, bool preserveView, CancellationToken token)
    {
        var entries = preserveView ? new List<DirectoryEntry>() : level.Entries;
        var identities = preserveView ? new HashSet<string>(StringComparer.Ordinal) : level.Identities;
        try
        {
            // Slots are published only at the end, so larger batches reduce dispatcher traffic while reading names.
            var request = new DirectoryRequest(level.Directory, generation, BatchSize: 512) { BypassCache = preserveView };
            await foreach (var batch in context.Directories.ReadAsync(request, token))
            {
                if (token.IsCancellationRequested || current is null || CurrentLevel != level || generation != readGeneration)
                    return;
                if (batch.Generation != generation)
                    continue;
                if (batch.DirectoryIdentity is { } identity && level.CanonicalIdentity is null)
                {
                    var parentIdentity = parentPane?.CurrentLevel?.CanonicalIdentity;
                    if (string.Equals(identity, parentIdentity, StringComparison.OrdinalIgnoreCase) ||
                        path.Take(path.Count - 1).Any(ancestor => string.Equals(identity, ancestor.CanonicalIdentity, StringComparison.OrdinalIgnoreCase)))
                    {
                        if (path.Count > 1)
                        {
                            NavigateBack(path.Count - 2);
                            ShowNavigationNotice("此目录指向已打开的上级文件夹。");
                        }
                        else if (parentPane is not null && current is { } child)
                        {
                            Close(child.Generation);
                            parentPane.ShowNavigationNotice("此目录指向已打开的上级文件夹。");
                        }
                        return;
                    }
                    level.CanonicalIdentity = identity;
                }

                if (batch.Status == DirectoryBatchStatus.Items)
                {
                    foreach (var entry in batch.Entries)
                        if (identities.Add(entry.Source.StableId))
                            entries.Add(entry);
                    if (!preserveView && visibleProgressGeneration == generation && Stopwatch.GetElapsedTime(level.LastProgressUpdate).TotalMilliseconds >= 50)
                    {
                        PresentLevel(level);
                        level.LastProgressUpdate = Stopwatch.GetTimestamp();
                        await Dispatcher.Yield(DispatcherPriority.Background);
                    }
                    continue;
                }

                if (!preserveView)
                    level.CompleteMs = Stopwatch.GetElapsedTime(level.Started).TotalMilliseconds;
                if (preserveView && batch.Status != DirectoryBatchStatus.Completed)
                    return; // Keep the last complete snapshot when an observed change cannot be read yet.
                if (entries.Count > 0 || preserveView)
                {
                    var sorted = entries.ToArray();
                    var arrangement = ArrangementForRead(level, preserveView);
                    var revision = orderRevision;
                    var prepared = await Task.Run(() => PrepareEntries(sorted, arrangement), token);
                    if (token.IsCancellationRequested || CurrentLevel != level || generation != readGeneration)
                        return;
                    level.Status = batch.Status;
                    level.Prepared = prepared with { KeepFrame = preserveView, OrderRevision = revision };
                    SettlePendingSort();
                }
                else
                {
                    level.Status = batch.Status;
                    PresentLevel(level);
                }
                return;
            }

            if (!preserveView && !token.IsCancellationRequested && CurrentLevel == level && level.Status == DirectoryBatchStatus.Items)
            {
                level.Status = DirectoryBatchStatus.Failed;
                PresentLevel(level);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception)
        {
            Debug.WriteLine(exception);
            if (!preserveView && !token.IsCancellationRequested && CurrentLevel == level)
            {
                level.Status = DirectoryBatchStatus.Failed;
                PresentLevel(level);
            }
        }
    }

    private void MarkFirstItem(Level level)
    {
        if (CurrentLevel == level && level.FirstItemMs is null && window!.Viewport.ContainerCount > 0)
            level.FirstItemMs = Stopwatch.GetElapsedTime(level.Started).TotalMilliseconds;
    }

    private void SettlePendingSort()
    {
        if (CurrentLevel is not { Prepared: { } prepared } level || window!.Viewport.HasPointerGesture || HasOwnMenu || IsArranging || orderSavePending)
            return;
        level.Prepared = null;
        var anchor = level.AwaitingScrollRestore ? level.Scroll : window.Viewport.ReadAnchor();
        level.AwaitingScrollRestore = false;
        var focused = !deferredOpeningLayout && window.Viewport.HasTileFocus;
        if (prepared.OrderRevision != orderRevision)
            prepared = prepared with { Entries = FolderOrdering.Sort(prepared.Entries, ArrangementForRead(level, prepared.KeepFrame)) };
        if (!level.ModeDetermined)
        {
            level.ModeDetermined = true;
            level.IsList = prepared.Entries.Count(entry => entry.Kind == DockItemKind.Document) > prepared.Entries.Length / 2;
        }
        // The service can deliver unsorted batches. Assign visible slots once the complete order is known.
        level.Entries.Clear();
        level.Entries.AddRange(prepared.Entries);
        if (prepared.KeepFrame)
        {
            level.Identities.Clear();
            level.Identities.UnionWith(prepared.Entries.Select(entry => entry.Source.StableId));
            level.Notice = null;
        }
        level.HasPublishedItems = true;
        level.Labels = prepared.Labels;
        RebuildFilter(level);
        var initialLayout = CommitOpeningLayout(level);
        if (!Reposition(keepFrame: prepared.KeepFrame))
            return;
        RestoreScroll(level, initialLayout ? level.Scroll : anchor);
        if (!ShowOpening())
            return;
        WatchDirectory(level);
        if (parentPane is null && sidePane is null && path.Count == 1 &&
            level.Entries.Any(entry => entry.Kind == DockItemKind.Folder) && CanUseSidePane())
        {
            sidePane = CreateSidePane();
            if (!window.IsOpeningAnimated)
                sidePane.ScheduleWarmUp();
        }
        if (level.RestoreFocusAfterRead)
        {
            level.RestoreFocusAfterRead = false;
            if (Find(level, level.Selection) < 0 && level.Matches.Count > 0)
                Select(level, level.Matches[Math.Clamp(level.PreviousSelectionIndex, 0, level.Matches.Count - 1)]);
            window.UpdateLayout();
            FocusSelection(ensureVisible: false);
        }
        else if (focused)
            FocusSelection(ensureVisible: false);
        else if (pendingKeyboardFocus && current is { Activity: DockFolderActivity.Held })
        {
            // Let layout create the initial tiles before attempting to focus one.
            var generation = readGeneration;
            window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (generation == readGeneration && current is { Activity: DockFolderActivity.Held } &&
                    CurrentLevel == level && pendingKeyboardFocus)
                {
                    pendingKeyboardFocus = false;
                    FocusSelection(ensureVisible: true);
                }
            }));
        }
    }

    private static PreparedEntries PrepareEntries(DirectoryEntry[] entries, FolderArrangement? order) =>
        new(FolderOrdering.Sort(entries, order), FolderEntryLabels.Create(entries));

    private void PresentLevel(Level level, bool refreshPlacement = true)
    {
        var readyToReveal = level.Status != DirectoryBatchStatus.Items || visibleProgressGeneration == readGeneration;
        if (deferredOpeningLayout && !readyToReveal)
            return;
        var initialLayout = CommitOpeningLayout(level);
        var failure = level.Status is DirectoryBatchStatus.Missing or DirectoryBatchStatus.AccessDenied or
            DirectoryBatchStatus.Unavailable or DirectoryBatchStatus.Failed;
        var statusText = level.Notice ?? (level.Matches.Count == 0 ? null :
            failure ? $"读取中断 · 已读取 {level.Entries.Count:N0} 项" :
            level.Filter.Length > 0 ? $"{level.Matches.Count:N0} / {level.Entries.Count:N0} 项" : null);
        var emptyText = level.Matches.Count > 0 ? null : level.Status switch
        {
            DirectoryBatchStatus.Items when level.Started == 0 || visibleProgressGeneration != readGeneration => null,
            DirectoryBatchStatus.Items when level.Filter.Length > 0 => "仍在查找…",
            DirectoryBatchStatus.Items when level.Entries.Count > 0 => $"正在读取文件夹… · 已读取 {level.Entries.Count:N0} 项",
            DirectoryBatchStatus.Items => "正在读取文件夹…",
            DirectoryBatchStatus.Completed when level.Filter.Length > 0 => "没有匹配的项目",
            DirectoryBatchStatus.Completed => "此文件夹为空",
            DirectoryBatchStatus.Missing => "找不到此文件夹",
            DirectoryBatchStatus.AccessDenied => "没有读取此文件夹的权限",
            DirectoryBatchStatus.Unavailable => "暂时无法读取此文件夹",
            DirectoryBatchStatus.Canceled => "已取消读取",
            _ => "无法读取此文件夹"
        };
        var statusWasVisible = window!.IsStatusVisible;
        window.Present(statusText, emptyText, failure && level.Matches.Count == 0);
        if (refreshPlacement && (initialLayout || statusWasVisible != window.IsStatusVisible))
        {
            var scroll = initialLayout ? level.Scroll : window.Viewport.ReadAnchor();
            if (Reposition())
            {
                RestoreScroll(level, scroll);
                if (initialLayout && pendingKeyboardFocus)
                    pendingKeyboardFocus = !window.FocusPanel();
            }
        }
        if (refreshPlacement && readyToReveal && ShowOpening() && level.Status == DirectoryBatchStatus.Completed)
            WatchDirectory(level);
    }

    private void ShowNavigationNotice(string notice)
    {
        if (CurrentLevel is not { } level)
            return;
        level.Notice = notice;
        PresentLevel(level);
    }

    private void FilterChanged()
    {
        if (settingSearch || CurrentLevel is not { } level)
            return;
        pendingKeyboardFocus = false;
        level.Filter = window!.Search.Text;
        level.Notice = null;
        level.AwaitingScrollRestore = false;
        RebuildFilter(level);
        if (Find(level, level.Selection) < 0)
            level.Selection = null;
        if (!Reposition())
            return;
        window.Viewport.ScrollToTop();
    }

    private void ShowSearch(bool selectAll)
    {
        if (CurrentLevel is not { } level || Group.State.IsMenuOpen)
            return;
        if (!window!.IsSearchVisible)
        {
            var scroll = window.Viewport.ReadAnchor();
            level.SearchRequested = true;
            if (Reposition())
                RestoreScroll(level, scroll);
        }
        window.Search.Focus();
        if (selectAll)
            window.Search.SelectAll();
    }

    private static void RebuildFilter(Level level)
    {
        level.Matches.Clear();
        if (!level.HasPublishedItems)
            return;
        if (level.Filter.Length == 0)
            level.Matches.AddRange(level.Entries);
        else
            level.Matches.AddRange(level.Entries.Where(entry => Matches(entry, level.Filter)));
    }

    private static bool Matches(DirectoryEntry entry, string filter) =>
        filter.Length == 0 || entry.DisplayName.Contains(filter, StringComparison.CurrentCultureIgnoreCase);

    private static int Find(Level level, string? stableId) => stableId is null ? -1 :
        level.Matches.FindIndex(entry => entry.Source.StableId == stableId);

    private void RestoreScroll(Level level, FolderScrollAnchor scroll) => window!.Viewport.RestoreAnchor(scroll, Find(level, scroll.StableId));

    private void Select(Level level, DirectoryEntry entry)
    {
        level.Selection = entry.Source.StableId;
        if (level.Notice is not null)
        {
            level.Notice = null;
            PresentLevel(level);
        }
        window!.Viewport.Select(level.Selection);
    }

    private void FocusSelection(bool ensureVisible)
    {
        if (window is not { IsVisible: true } panel || CurrentLevel is not { } level ||
            current is not { Activity: DockFolderActivity.Held } ||
            UseDesktopLayer && !DesktopWindowLayer.HasDesktopForeground())
            return;
        var index = Find(level, level.Selection);
        if (!panel.Viewport.FocusItem(index, ensureVisible))
            panel.FocusPanel();
    }

    private void RestoreKeyboardFocus()
    {
        if (deferredOpeningLayout || standbyWindow?.IsVisible == true || window is not { IsVisible: true } panel)
            return;
        var wasRestoringFocus = restoringKeyboardFocus;
        restoringKeyboardFocus = true;
        try
        {
            panel.SetHeld(true, UseDesktopLayer);
            FocusSelection(ensureVisible: false);
        }
        finally { restoringKeyboardFocus = wasRestoringFocus; }
    }

    internal void Invoke(DirectoryEntry entry, bool keepOpen)
    {
        if (deferredOpeningLayout || IsArranging || Group.State.IsMenuOpen || CurrentLevel is not { } level || current is null)
            return;
        PromoteToHeld();
        Select(level, entry);
        if (entry.Kind == DockItemKind.Folder)
        {
            if (string.Equals(parentPane?.CurrentLevel?.Directory.StableId, entry.Source.StableId, StringComparison.OrdinalIgnoreCase) ||
                path.Any(frame => string.Equals(frame.Directory.StableId, entry.Source.StableId, StringComparison.OrdinalIgnoreCase)))
            {
                ShowNavigationNotice("此目录指向已打开的上级文件夹。");
                return;
            }
            if (sidePane is { current: { } expanded } pane && string.Equals(pane.path[0].Directory.StableId,
                entry.Source.StableId, StringComparison.OrdinalIgnoreCase))
            {
                pane.Close(expanded.Generation);
                return;
            }
            if (parentPane is null && path.Count == 1 && CanUseSidePane())
            {
                OpenSidePane(entry);
                return;
            }
            if (sidePane?.current is { } side)
                sidePane.Close(side.Generation);
            var viewport = window!.Viewport;
            level.Scroll = viewport.ReadAnchor();
            BeginLevelTransition(viewport.MenuPointFor(Find(level, entry.Source.StableId)));
            path.Add(new(entry.Source, entry.DisplayName, FolderOpenMode.Automatic));
            TrimHistory();
            StartRead(path[^1]);
            return;
        }
        Launch(entry.Source, entry.Launch, entry.DisplayName, keepOpen);
    }

    private void OpenSidePane(DirectoryEntry entry)
    {
        if (current is not { } shown || placement is null || entry.Source.FileSystemPath is not { Length: > 0 } directory)
            return;
        var pane = sidePane ??= CreateSidePane();
        var id = Guid.NewGuid();
        var item = new DockItem(id, entry.DisplayName, DockItemKind.Folder, new(DockSourceKind.FileSystem, directory), entry.Launch);
        var sourcePoint = CurrentLevel is { } level ? window?.Viewport.MenuPointFor(Find(level, entry.Source.StableId)) : null;
        switchingSide = true;
        try
        {
            pane.OpenPane(new(item, SideAnchor(id), DockFolderActivity.Held, ++sideGeneration, shown.OwnerHwnd, shown.ExplicitClick),
                entry.Source, sourcePoint);
        }
        finally { switchingSide = false; }
    }

    private DockFolderPanel CreateSidePane()
    {
        var pane = new DockFolderPanel(context, attachToDesktop, this);
        pane.StateChanged += (_, _) =>
        {
            var isOpen = pane.State.IsOpen;
            if (!isOpen && sideWasOpen && !switchingSide && current is { Activity: DockFolderActivity.Held } && window is not null)
                RestoreKeyboardFocus();
            sideWasOpen = isOpen;
            ReportState();
        };
        return pane;
    }

    private DockAnchor SideAnchor(Guid itemId) => new(itemId, placement!.Value.Bounds, DockEdge.Left);

    private bool CanUseSidePane()
    {
        if (current is not { } open || placement is not { } frame)
            return false;
        var (area, scale) = PanelNative.GetMonitor(open.Anchor, open.OwnerHwnd);
        return FolderPanelPlacement.CanOpenBeside(frame.Bounds, area, scale);
    }

    private void OpenExplorer()
    {
        if (CurrentLevel is { } level && current is not null && menu is null)
            Launch(level.Directory, new(DockLaunchKind.ShellItem), level.Title, (Keyboard.Modifiers & ModifierKeys.Control) != 0);
    }

    private void Launch(ShellSourceIdentity source, DockLaunchTarget target, string name, bool keepOpen,
        ShellLaunchMode mode = ShellLaunchMode.Open, Func<LaunchRequest, Task<LaunchResult>>? command = null, string action = "打开")
    {
        var group = Group;
        var request = group.current!;
        var owner = request.OwnerHwnd != 0 ? request.OwnerHwnd : window!.Handle;
        if (keepOpen)
            group.keepAcrossActivation = true;
        else
            group.Close(request.Generation);
        _ = group.ObserveLaunchAsync(new(source, target, request.Generation, owner, mode), name, command, action);
    }

    private async Task ObserveLaunchAsync(LaunchRequest request, string displayName,
        Func<LaunchRequest, Task<LaunchResult>>? command, string action)
    {
        try
        {
            var result = await (command is null ? context.Launcher.LaunchAsync(request) : command(request));
            if (disposed || result.Generation != request.Generation || highestGeneration != request.Generation)
                return;
            var reason = result.Status switch
            {
                ShellLaunchStatus.Missing => "找不到目标",
                ShellLaunchStatus.AccessDenied => "操作没有权限",
                ShellLaunchStatus.Failed or ShellLaunchStatus.Unavailable => $"无法{action}",
                _ => null
            };
            if (reason is not null)
                context.Notify($"{reason} · {displayName}");
        }
        catch (Exception exception)
        {
            Debug.WriteLine(exception);
            if (!disposed && highestGeneration == request.Generation)
                context.Notify($"无法{action} · {displayName}");
        }
    }

    internal async Task OpenMenuAsync(DirectoryEntry entry, ScreenPixelPoint point)
    {
        if (Group.State.IsMenuOpen || CurrentLevel is not { } level || current is not { } active)
            return;
        PromoteToHeld();
        Select(level, entry);
        await OpenNativeMenuAsync(entry, point, active, level, extended: false);
    }

    private async Task OpenNativeMenuAsync(DirectoryEntry entry, ScreenPixelPoint point, DockFolderRequest active, Level level, bool extended)
    {
        var opened = new MenuSession(Interlocked.Increment(ref menuGeneration), active.Generation, level, extended);
        menu = opened;
        using var prepared = extended ? inlineMenu?.TakePreparation() : null;
        if (extended)
            ClearInlineMenu();
        ReportState();
        ShellMenuStatus status;
        var token = opened.Token;
        try
        {
            if (extended)
            {
                // Commit the closed inline menu before its native replacement takes focus.
                await Dispatcher.Yield(DispatcherPriority.Background);
                token.ThrowIfCancellationRequested();
            }
            var request = new ShellMenuRequest(window!.Handle, entry.Source, point, opened.Generation);
            var result = await (extended
                ? prepared?.ShowAsync(request, token) ?? context.Commands!.ShowMoreOptionsAsync(request, token)
                : context.Menus.OpenAsync(request, token));
            status = result.Generation == opened.Generation ? result.Status : ShellMenuStatus.Canceled;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { status = ShellMenuStatus.Canceled; }
        catch (Exception exception) { Debug.WriteLine(exception); status = ShellMenuStatus.Failed; }
        finally { opened.Dispose(); }

        if (menu != opened || current?.Generation != opened.PanelGeneration || CurrentLevel != opened.Level)
            return;
        menu = null;
        if (!extended && status == ShellMenuStatus.Unavailable)
        {
            var commands = context.Commands;
            var nextMenu = new InlineMenuRequest(entry, level, active.Generation, point);
            inlineMenu = nextMenu;
            window!.ShowFileMenu(point, supportsFileActions: entry.Source.FileSystemPath is { } path && Path.IsPathFullyQualified(path),
                canLocate: commands?.CanLocate(entry.Source) == true, canRunAs: commands?.CanRunAs(entry.Source, entry.Kind) == true,
                canOpenNewWindow: entry.Kind is DockItemKind.Application or DockItemKind.Shortcut,
                canShowMore: commands?.CanShowMoreOptions(entry.Source) == true, prepareMore: () =>
                {
                    if (ReferenceEquals(inlineMenu, nextMenu))
                        nextMenu.Preparation ??= commands?.PrepareMoreOptions(entry.Source);
                });
            ReportState();
            return;
        }
        ReportState();
        SettlePendingSort();
        RestoreKeyboardFocus();
        if (status == ShellMenuStatus.CommandDispatched)
            ReloadAfterCommand(level);
        if (status is ShellMenuStatus.Failed or ShellMenuStatus.Unavailable)
            ShowNavigationNotice("未能打开系统菜单，请重试。");
    }

    private void DismissFileMenu(bool restoreFocus)
    {
        if (inlineMenu is null)
            return;
        ClearInlineMenu();
        ReportState();
        SettlePendingSort();
        if (restoreFocus)
            RestoreKeyboardFocus();
    }

    private void ClearInlineMenu()
    {
        var closed = inlineMenu;
        inlineMenu = null;
        closed?.TakePreparation()?.Dispose();
        window?.ClearFileMenu();
    }

    private bool DismissMenusForPointer()
    {
        if (inlineMenu is not null)
        {
            DismissFileMenu(restoreFocus: false);
            return true;
        }
        if (!HasOwnMenu)
            return false;
        CancelMenu();
        window!.CloseBreadcrumbMenu();
        ReportState();
        SettlePendingSort();
        return true;
    }

    internal async Task RunFileCommandAsync(FolderFileCommand command)
    {
        if (inlineMenu is not { } selected || current is not { } shown || shown.Generation != selected.PanelGeneration ||
            CurrentLevel != selected.Level)
            return;
        var entry = selected.Entry;
        var commands = context.Commands;
        if (command == FolderFileCommand.MoreOptions && commands?.CanShowMoreOptions(entry.Source) == true)
        {
            await OpenNativeMenuAsync(entry, selected.Position, shown, selected.Level, extended: true);
            return;
        }

        DismissFileMenu(restoreFocus: command is FolderFileCommand.Cut or FolderFileCommand.Copy or FolderFileCommand.Recycle);
        switch (command)
        {
            case FolderFileCommand.Open:
                Launch(entry.Source, entry.Launch, entry.DisplayName, keepOpen: false);
                return;
            case FolderFileCommand.NewWindow when entry.Kind is DockItemKind.Application or DockItemKind.Shortcut:
                Launch(entry.Source, entry.Launch, entry.DisplayName, keepOpen: false, mode: ShellLaunchMode.NewWindow, action: "打开新窗口");
                return;
            case FolderFileCommand.Locate when commands?.CanLocate(entry.Source) == true:
                Launch(entry.Source, entry.Launch, entry.DisplayName, keepOpen: false,
                    command: request => commands.LocateAsync(request), action: "打开文件所在位置");
                return;
            case FolderFileCommand.RunAs when commands?.CanRunAs(entry.Source, entry.Kind) == true:
                Launch(entry.Source, entry.Launch, entry.DisplayName, keepOpen: false,
                    command: request => commands.RunAsAsync(request), action: "以管理员身份打开");
                return;
            case FolderFileCommand.Locate or FolderFileCommand.RunAs or FolderFileCommand.NewWindow or FolderFileCommand.MoreOptions:
                return;
        }
        if (entry.Source.FileSystemPath is not { } path || !Path.IsPathFullyQualified(path))
            return;

        var actions = Group.fileActions ??= new WindowsShellFileActions();
        var call = Interlocked.Increment(ref menuGeneration);
        var owner = window!.Handle;
        ShellFileActionResult result;
        try
        {
            result = command switch
            {
                FolderFileCommand.Cut => await actions.CutAsync(entry.Source, call),
                FolderFileCommand.Copy => await actions.CopyAsync(entry.Source, call),
                FolderFileCommand.Recycle => await actions.RecycleAsync(entry.Source, owner, call),
                FolderFileCommand.Properties => await actions.ShowPropertiesAsync(entry.Source, owner, call),
                _ => new(call, ShellFileActionStatus.Unavailable)
            };
        }
        catch (Exception exception)
        {
            Debug.WriteLine(exception);
            result = new(call, ShellFileActionStatus.Failed);
        }
        if (result.Generation != call || current?.Generation != selected.PanelGeneration || CurrentLevel != selected.Level)
            return;

        switch (result.Status)
        {
            case ShellFileActionStatus.CutPrepared:
                ShowNavigationNotice($"已剪切 {entry.DisplayName}，可在资源管理器中粘贴。");
                break;
            case ShellFileActionStatus.CopyPrepared:
                ShowNavigationNotice($"已复制 {entry.DisplayName}，可在资源管理器中粘贴。");
                break;
            case ShellFileActionStatus.Recycled:
                ReloadAfterCommand(selected.Level);
                break;
            case ShellFileActionStatus.Missing:
                ShowNavigationNotice("此项目已不存在。请刷新文件夹。");
                break;
            case ShellFileActionStatus.AccessDenied:
                ShowNavigationNotice("Windows 拒绝了文件操作。");
                break;
            case ShellFileActionStatus.Unavailable:
                ShowNavigationNotice(command == FolderFileCommand.Recycle ? "此项目无法移到回收站。" : "Windows 暂时无法执行该操作。");
                break;
            case ShellFileActionStatus.Failed:
                ShowNavigationNotice("未能完成文件操作，请重试。");
                break;
        }
    }

    private void ReloadAfterCommand(Level level, bool restoreFocus = true)
    {
        level.Scroll = window!.Viewport.ReadAnchor();
        level.AwaitingScrollRestore = true;
        level.RestoreFocusAfterRead = restoreFocus;
        level.PreviousSelectionIndex = Math.Max(0, Find(level, level.Selection));
        StartRead(level, preserveView: true);
    }

    private void CancelMenu()
    {
        if (menu is not { } existing)
            return;
        menu = null;
        existing.Cancel();
        if (!existing.IsExtended)
            _ = CloseMenuAsync(existing.Generation);
    }

    private async Task CloseMenuAsync(long generation)
    {
        try { await context.Menus.CloseAsync(generation); }
        catch (Exception exception) { Debug.WriteLine(exception); }
    }

    private void Back()
    {
        if (IsArranging)
        {
            EndArrangement();
            return;
        }
        if (sidePane?.current is not null)
            sidePane.Back();
        else if (path.Count > 1)
            NavigateBack(path.Count - 2);
        else if (parentPane is not null && current is { } child)
        {
            ProtectNavigationInput();
            Close(child.Generation);
        }
    }

    internal void Escape()
    {
        if (CurrentLevel is not { } level || current is not { } active)
            return;
        if (menu is { } opened)
        {
            if (opened.IsExtended)
                opened.Cancel();
            else
                _ = CloseMenuAsync(opened.Generation);
        }
        else if (inlineMenu is not null)
            DismissFileMenu(restoreFocus: true);
        else if (breadcrumbMenu)
        {
            window!.CloseBreadcrumbMenu();
            RestoreKeyboardFocus();
        }
        else if (parentPane?.HasOwnMenu == true)
            parentPane.Escape();
        else if (sidePane?.current is not null)
            sidePane.Escape();
        else if (IsArranging)
            EndArrangement();
        else if (level.Filter.Length > 0)
        {
            level.SearchRequested = false;
            window!.Search.Clear();
        }
        else if (path.Count > 1)
            Back();
        else
            Close(active.Generation);
    }

    private void NavigateBack(int index)
    {
        if (index < 0 || index >= path.Count - 1 || menu is not null)
            return;
        StopRead();
        ++readGeneration;
        path.RemoveRange(index + 1, path.Count - index - 1);
        var restored = path[^1];
        if (deferredOpeningLayout && windowLevel == restored && window is { IsVisible: true } existing &&
            restored.Status != DirectoryBatchStatus.Items)
        {
            ProtectNavigationInput();
            deferredOpeningLayout = false;
            existing.IsHitTestVisible = true;
            RestoreKeyboardFocus();
            WatchDirectory(restored);
            return;
        }

        BeginLevelTransition();
        restored.RestoreFocusOnOpening = true;
        if (restored.Status == DirectoryBatchStatus.Items)
            StartRead(restored);
        else
            PresentLevel(restored);
    }

    private void Retry()
    {
        if (CurrentLevel is not { } level || menu is not null)
            return;
        level.ResetEntries();
        level.Notice = null;
        StartRead(level);
        Reposition();
    }

    private void TrimHistory()
    {
        const int historyEntriesLimit = 20000;
        var historicalEntries = path.Take(path.Count - 1).Sum(level => level.Entries.Count);
        foreach (var level in path.Take(path.Count - 1))
        {
            if (historicalEntries <= historyEntriesLimit)
                return;
            historicalEntries -= level.Entries.Count;
            level.ResetEntries();
            level.AwaitingScrollRestore = true;
        }
    }

    private void KeyDown(object sender, KeyEventArgs e)
    {
        if (CurrentLevel is not { } level || current is null)
            return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;
        if (key == Key.Escape)
        {
            e.Handled = true;
            Escape();
            return;
        }
        if (modifiers.HasFlag(ModifierKeys.Alt) && key == Key.Left && !Group.State.IsMenuOpen)
        {
            e.Handled = true;
            Back();
            return;
        }
        if (deferredOpeningLayout)
        {
            e.Handled = true;
            return;
        }
        if (Group.State.IsMenuOpen || IsArranging)
            return;
        if (modifiers.HasFlag(ModifierKeys.Control) && key == Key.F)
        {
            e.Handled = true;
            ShowSearch(selectAll: true);
            return;
        }

        var searchFocused = window!.Search.IsKeyboardFocusWithin;
        if (!searchFocused && !window.Viewport.HasTileFocus && key is not (Key.Down or Key.Up or Key.Home or Key.End))
            return;
        var index = Find(level, level.Selection);
        if (level.Matches.Count == 0)
            return;
        if (!searchFocused && (key == Key.Apps || key == Key.F10 && modifiers.HasFlag(ModifierKeys.Shift)))
        {
            e.Handled = true;
            var target = Math.Max(0, index);
            window.Viewport.FocusItem(target, ensureVisible: true);
            if (window.Viewport.MenuPointFor(target) is { } point)
                _ = OpenMenuAsync(level.Matches[target], point);
            return;
        }
        if (key == Key.Enter)
        {
            e.Handled = true;
            Invoke(level.Matches[Math.Max(0, index)], modifiers.HasFlag(ModifierKeys.Control));
            return;
        }

        var columns = placement?.Columns ?? 1;
        var page = window.Viewport.VisibleCount;
        var movement = key switch
        {
            Key.Down when searchFocused || index < 0 => 0,
            Key.Up when !searchFocused && index < 0 => level.Matches.Count - 1,
            Key.Up when !searchFocused => index - columns,
            Key.Down => index + columns,
            Key.Left when !searchFocused => index - 1,
            Key.Right when !searchFocused => index + 1,
            Key.PageUp when !searchFocused => index - page,
            Key.PageDown when !searchFocused => index + page,
            Key.Home when !searchFocused => 0,
            Key.End when !searchFocused => level.Matches.Count - 1,
            _ => (int?)null
        };
        if (movement is not { } targetIndex)
            return;
        e.Handled = true;
        targetIndex = Math.Clamp(targetIndex, 0, level.Matches.Count - 1);
        Select(level, level.Matches[targetIndex]);
        window.Viewport.FocusItem(targetIndex, ensureVisible: true);
    }

    private void TypeToFilter(object sender, TextCompositionEventArgs e)
    {
        if (deferredOpeningLayout || IsArranging || window!.Search.IsKeyboardFocusWithin || Group.State.IsMenuOpen || string.IsNullOrEmpty(e.Text) ||
            e.Text.Any(char.IsControl) || (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0)
            return;
        ShowSearch(selectAll: false);
        window.Search.CaretIndex = window.Search.Text.Length;
        window.Search.SelectedText = e.Text;
        window.Search.CaretIndex = window.Search.Text.Length;
        e.Handled = true;
    }

    internal FolderPanelObservation Observe()
    {
        var level = CurrentLevel;
        var viewport = window?.Viewport;
        return new(path.Count, level?.Directory.StableId, level?.Status, level?.Entries.Count ?? 0,
            level?.Matches.Count ?? 0, level?.IsList ?? false, level?.Filter ?? "", level?.Selection,
            level?.FirstItemMs, level?.CompleteMs, viewport?.ContainerCount ?? 0, viewport?.PeakContainerCount ?? 0,
            viewport?.IconsRequested ?? 0, viewport?.VisibleCount ?? 0, viewport?.VerticalOffset ?? 0,
            viewport?.ReadAnchor().StableId, level?.Notice, placement?.IconSize ?? 0, placement?.RowHeight ?? 0,
            placement?.ItemSpacing ?? 0);
    }

    private sealed class Level(ShellSourceIdentity directory, string title, FolderOpenMode mode)
    {
        public ShellSourceIdentity Directory { get; } = directory;
        public string Title { get; } = title;
        public List<DirectoryEntry> Entries { get; } = [];
        public List<DirectoryEntry> Matches { get; } = [];
        public IReadOnlyDictionary<string, FolderEntryLabel> Labels { get; set; } = FolderEntryLabels.Empty;
        public HashSet<string> Identities { get; } = new(StringComparer.Ordinal);
        public string Filter { get; set; } = "";
        public bool SearchRequested { get; set; }
        public string? Selection { get; set; }
        public string? Notice { get; set; }
        public string? CanonicalIdentity { get; set; }
        public FolderScrollAnchor Scroll { get; set; } = new(null, 0, 0);
        public DirectoryBatchStatus Status { get; set; } = DirectoryBatchStatus.Items;
        public bool IsList { get; set; } = mode == FolderOpenMode.List;
        public bool ModeDetermined { get; set; } = mode is FolderOpenMode.List or FolderOpenMode.Grid;
        public PreparedEntries? Prepared { get; set; }
        public bool HasPublishedItems { get; set; }
        public bool AwaitingScrollRestore { get; set; }
        public bool RestoreFocusAfterRead { get; set; }
        public bool RestoreFocusOnOpening { get; set; }
        public int PreviousSelectionIndex { get; set; }
        public long ViewGeneration { get; set; }
        public long Started { get; set; }
        public long LastProgressUpdate { get; set; }
        public double? FirstItemMs { get; set; }
        public double? CompleteMs { get; set; }

        public void ResetEntries()
        {
            Entries.Clear();
            Matches.Clear();
            Labels = FolderEntryLabels.Empty;
            Identities.Clear();
            Status = DirectoryBatchStatus.Items;
            Prepared = null;
            HasPublishedItems = false;
            CanonicalIdentity = null;
        }
    }

    private sealed record PreparedEntries(DirectoryEntry[] Entries, IReadOnlyDictionary<string, FolderEntryLabel> Labels,
        bool KeepFrame = false, long OrderRevision = 0);

    private sealed class MenuSession(long generation, long panelGeneration, Level level, bool isExtended) : IDisposable
    {
        private readonly CancellationTokenSource cancellation = new();
        public long Generation { get; } = generation;
        public long PanelGeneration { get; } = panelGeneration;
        public Level Level { get; } = level;
        public bool IsExtended { get; } = isExtended;
        public CancellationToken Token => cancellation.Token;
        public void Cancel() => cancellation.Cancel();
        public void Dispose() => cancellation.Dispose();
    }

    private sealed record InlineMenuRequest(DirectoryEntry Entry, Level Level, long PanelGeneration, ScreenPixelPoint Position)
    {
        internal IShellMenuPreparation? Preparation { get; set; }

        internal IShellMenuPreparation? TakePreparation()
        {
            var value = Preparation;
            Preparation = null;
            return value;
        }
    }
}

internal sealed record FolderPanelObservation(int Depth, string? DirectoryId, DirectoryBatchStatus? Status, int Count,
    int Matches, bool IsList, string Filter, string? Selection, double? FirstItemMs, double? CompleteMs,
    int Containers, int PeakContainers, int IconRequests, int VisibleCapacity, double ScrollOffset, string? ScrollAnchor,
    string? Notice, double IconSize, double RowHeight, double ItemSpacing);
