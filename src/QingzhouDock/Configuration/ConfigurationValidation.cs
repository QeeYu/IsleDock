namespace QingzhouDock.Configuration;

public static class ConfigurationValidation
{
    public static bool IsValid(DockConfiguration configuration)
    {
        if (configuration.SchemaVersion != DockConfiguration.CurrentSchemaVersion ||
            configuration.Items.IsDefault || configuration.Layout is not { } layout ||
            configuration.Behavior is not { } behavior)
        {
            return false;
        }

        return Enum.IsDefined(layout.Edge) && Enum.IsDefined(layout.Theme) &&
            double.IsFinite(layout.IconSize) && layout.IconSize > 0 &&
            double.IsFinite(layout.IconSpacing) && layout.IconSpacing >= 0 &&
            double.IsFinite(layout.Magnification) && layout.Magnification >= 1 &&
            double.IsFinite(layout.BackgroundOpacity) && layout.BackgroundOpacity is >= 0 and <= 1 &&
            double.IsFinite(layout.FolderPanelIconSize) && layout.FolderPanelIconSize is >= 12 and <= 96 &&
            layout.FolderPanelIconSpacing is >= 0 and <= 24 && layout.AnchorFraction is >= 0 and <= 1 &&
            layout.EdgeOffset is >= 0 and <= 200 && layout.FolderPanelGap is >= 0 and <= DockLayout.MaximumFolderPanelGap &&
            layout.FolderPanelWidthPercent is >= DockLayout.MinimumFolderPanelWidth and <= DockLayout.MaximumFolderPanelWidth &&
            layout.FolderPanelMaxHeightPercent is >= DockLayout.MinimumFolderPanelHeight and <= DockLayout.MaximumFolderPanelHeight &&
            Enum.IsDefined(behavior.NewWindowGesture) &&
            Enum.IsDefined(behavior.AutoHide) && behavior.FolderHoverDelayMs >= 0 &&
            behavior.AnimationSpeed is >= DockBehavior.MinimumAnimationSpeed and <= DockBehavior.MaximumAnimationSpeed &&
            behavior.FolderLeaveDelayMs >= 0 && IsValid(behavior.ShowDockHotkey) &&
            configuration.FolderArrangements is not null && configuration.FolderArrangements.All(pair =>
                !string.IsNullOrWhiteSpace(pair.Key) && pair.Value is { } arrangement && Enum.IsDefined(arrangement.Mode) &&
                !arrangement.Entries.IsDefault && arrangement.Entries.All(key => !string.IsNullOrWhiteSpace(key))) &&
            configuration.Items.All(IsValid) &&
            configuration.Items.Select(item => item.Id).Distinct().Count() == configuration.Items.Length;
    }

    private static bool IsValid(DockItem? item) =>
        item is { Source: { } source, Launch: { } launch } &&
        item.Id != Guid.Empty && !string.IsNullOrWhiteSpace(item.DisplayName) &&
        Enum.IsDefined(item.Kind) && Enum.IsDefined(item.FolderOpenMode) &&
        (item.Icon is null || !string.IsNullOrWhiteSpace(item.Icon.Path)) &&
        (item.IconSize is null or (>= DockItem.MinimumIconSize and <= DockItem.MaximumIconSize)) &&
        IsValid(item.Hotkey) && IsValid(source) && IsValid(launch, source);

    private static bool IsValid(DockItemSource source) =>
        source.Kind switch
        {
            DockSourceKind.KnownLocation => source.KnownLocation is { } location &&
                Enum.IsDefined(location) && source.Path is null,
            DockSourceKind.FileSystem or DockSourceKind.Url => source.KnownLocation is null &&
                !string.IsNullOrWhiteSpace(source.Path),
            _ => false
        };

    private static bool IsValid(DockLaunchTarget launch, DockItemSource source) =>
        launch.Kind switch
        {
            DockLaunchKind.KnownLocation => launch.KnownLocation is { } location &&
                Enum.IsDefined(location) && launch.Target is null,
            DockLaunchKind.ShellItem => launch.KnownLocation is null &&
                (!string.IsNullOrWhiteSpace(launch.Target) || source.Kind == DockSourceKind.FileSystem),
            DockLaunchKind.Program or DockLaunchKind.Url => launch.KnownLocation is null &&
                !string.IsNullOrWhiteSpace(launch.Target),
            _ => false
        };

    private static bool IsValid(DockHotkey? hotkey) =>
        hotkey is null || (hotkey.VirtualKey is > 0 and <= 0xfe &&
            (hotkey.Modifiers & ~(DockKeyModifiers.Alt | DockKeyModifiers.Control |
                DockKeyModifiers.Shift | DockKeyModifiers.Windows)) == 0);
}
