using System.Collections.Immutable;

namespace QingzhouDock.Configuration;

public sealed record DockConfiguration
{
    public const int CurrentSchemaVersion = 2;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public ImmutableArray<DockItem> Items { get; init; } = [];
    public DockLayout Layout { get; init; } = new();
    public DockBehavior Behavior { get; init; } = new();
    public ImmutableDictionary<string, FolderArrangement> FolderArrangements { get; init; } = ImmutableDictionary<string, FolderArrangement>.Empty;

    public static DockConfiguration Empty { get; } = new();
}

// Array order is display order. Reordering keeps each item's ID.
public sealed record DockItem(
    Guid Id,
    string DisplayName,
    DockItemKind Kind,
    DockItemSource Source,
    DockLaunchTarget Launch,
    DockIcon? Icon = null,
    FolderOpenMode FolderOpenMode = FolderOpenMode.Automatic,
    DockHotkey? Hotkey = null)
{
    public const double MinimumIconSize = 12;
    public const double MaximumIconSize = 256;

    public double? IconSize { get; init; }

    public double ResolveIconSize(DockLayout layout) =>
        Math.Clamp(IconSize ?? layout.IconSize, MinimumIconSize, MaximumIconSize);
}

public enum DockItemKind { Application, Shortcut, InternetShortcut, Document, Folder, SystemLocation }
public enum DockSourceKind { FileSystem, KnownLocation, Url }
public enum DockLaunchKind { ShellItem, Program, Url, KnownLocation }
public enum DockKnownLocation { ThisPc, RecycleBin }
public enum FolderOpenMode { Automatic, Grid, List, Explorer }
public enum FolderSortMode { FoldersFirst, Name, Manual }
public sealed record FolderArrangement(FolderSortMode Mode, ImmutableArray<string> Entries);
public enum DockEdge { Top, Right, Bottom, Left }
public enum DockTheme { System, Light, Dark }
public enum DockAutoHide { Never, WhenPointerLeaves }

// A shortcut's source is the .lnk/.url file, independent of its resolved launch target.
public sealed record DockItemSource(DockSourceKind Kind, string? Path = null, DockKnownLocation? KnownLocation = null);

// For a shortcut, Target is its resolved destination when known. Source remains available to the launcher.
public sealed record DockLaunchTarget(
    DockLaunchKind Kind,
    string? Target = null,
    string? Arguments = null,
    string? WorkingDirectory = null,
    DockKnownLocation? KnownLocation = null,
    string? NewWindowArguments = null);

public sealed record DockIcon(string Path, int? ResourceIndex = null);

[Flags]
public enum DockKeyModifiers { None = 0, Alt = 1, Control = 2, Shift = 4, Windows = 8 }

// Only explicitly confirmed bindings are stored. Null signifies an unassigned hotkey.
public sealed record DockHotkey(DockKeyModifiers Modifiers, int VirtualKey);

public sealed record DockLayout(
    DockEdge Edge = DockEdge.Bottom,
    string? MonitorId = null,
    double IconSize = 36,
    double IconSpacing = 8,
    double Magnification = 1.3,
    DockTheme Theme = DockTheme.System,
    bool RespectWorkArea = true,
    double BackgroundOpacity = 1,
    double FolderPanelIconSize = 32,
    double FolderPanelIconSpacing = 8,
    double AnchorFraction = 0.5,
    double EdgeOffset = 4,
    bool PositionLocked = true,
    double FolderPanelGap = 4)
{
    public const double MinimumFolderPanelWidth = 40;
    public const double MaximumFolderPanelWidth = 160;
    public const double MinimumFolderPanelHeight = 25;
    public const double MaximumFolderPanelHeight = 85;
    public const double DefaultFolderPanelWidth = 100;
    public const double DefaultFolderPanelHeight = 55;
    public const double MaximumFolderPanelGap = 120;

    public double FolderPanelWidthPercent { get; init; } = DefaultFolderPanelWidth;
    public double FolderPanelMaxHeightPercent { get; init; } = DefaultFolderPanelHeight;
    public bool FolderPanelAvoidMagnifiedDock { get; init; } = true;
}

public enum DockNewWindowGesture { ControlClick, MiddleClick }

public sealed record DockBehavior(
    DockAutoHide AutoHide = DockAutoHide.Never,
    bool HoverFolderPreview = true,
    int FolderHoverDelayMs = 350,
    int FolderLeaveDelayMs = 300,
    bool SuppressInFullscreen = true,
    bool ReduceMotion = false,
    bool StartWithWindows = false,
    DockHotkey? ShowDockHotkey = null,
    DockNewWindowGesture NewWindowGesture = DockNewWindowGesture.ControlClick,
    bool AutoCloseHeldFoldersOnPointerLeave = false)
{
    public const double MinimumAnimationSpeed = 50;
    public const double MaximumAnimationSpeed = 200;

    public double AnimationSpeed { get; init; } = 100;
    public bool HoverSwitchHeldFolders { get; init; } = true;
    public bool StartTaskbarEngineWithDock { get; init; }
    public bool? ReduceDockAnimation { get; init; }
    public bool? ReduceFolderOpeningAnimation { get; init; }

    // Older profiles used one switch for both surfaces.
    internal bool DockAnimationReduced => ReduceDockAnimation ?? ReduceMotion;
    internal bool FolderOpeningAnimationReduced => ReduceFolderOpeningAnimation ?? ReduceMotion;
    internal bool InterfaceAnimationReduced => DockAnimationReduced && FolderOpeningAnimationReduced;

    internal double ScaleAnimationDuration(double milliseconds) =>
        milliseconds * 100 / Math.Clamp(AnimationSpeed, MinimumAnimationSpeed, MaximumAnimationSpeed);
}
