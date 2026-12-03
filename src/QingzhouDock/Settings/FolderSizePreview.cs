using System.Globalization;
using System.Windows;
using System.Windows.Media;
using QingzhouDock.Configuration;
using QingzhouDock.FolderPanel;
using QingzhouDock.Services;

namespace QingzhouDock.Settings;

internal sealed class FolderSizePreview : FrameworkElement
{
    private static readonly ScreenPixelRect workArea = new(0, 0, 1280, 720);
    private static readonly Typeface textFace = new(new FontFamily("Segoe UI Variable, Microsoft YaHei UI"),
        FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface headingFace = new(textFace.FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface symbolFace = new("Segoe Fluent Icons");
    private static readonly string[] sampleNames = ["素材", "文档", "参考", "图片", "清单", "归档", "笔记", "草稿", "表格"];
    private DockLayout layout = new();
    private ImageSource? folderIcon, documentIcon;

    internal DockLayout Layout
    {
        get => layout;
        set
        {
            if (layout == value)
                return;
            layout = value;
            InvalidateVisual();
        }
    }

    internal FolderPanelPlacement Sample => Calculate(layout.FolderPanelWidthPercent, layout.FolderPanelMaxHeightPercent);
    internal Rect SampleContentBounds => PreviewBounds(Sample);
    internal bool HasShellIcons => folderIcon is not null && documentIcon is not null;

    internal void SetShellIcon(DockItemKind kind, ImageSource icon)
    {
        if (kind == DockItemKind.Folder)
            folderIcon = icon;
        else if (kind == DockItemKind.Document)
            documentIcon = icon;
        InvalidateVisual();
    }

    private Rect PreviewBounds(FolderPanelPlacement sample)
    {
        double spaceWidth = Math.Max(0, ActualWidth - 36), spaceHeight = Math.Max(0, ActualHeight - 56);
        var largest = Calculate(DockLayout.MaximumFolderPanelWidth, DockLayout.MaximumFolderPanelHeight);
        // Use one scale across the slider ranges so changing height does not also change the apparent width.
        double zoom = Math.Min(spaceWidth / largest.Width, spaceHeight / largest.Height);
        double width = sample.Width * zoom, height = sample.Height * zoom;
        return new((ActualWidth - width) / 2, 38 + (spaceHeight - height) / 2, width, height);
    }

    private FolderPanelPlacement Calculate(double width, double height) => FolderPanelPlacement.Calculate(
        new(Guid.Empty, new(610, 676, 670, 704), DockEdge.Bottom), workArea, 1, itemCount: 256, list: false,
        preferredIconSize: layout.FolderPanelIconSize, preferredSpacing: layout.FolderPanelIconSpacing,
        widthPercent: width, maxHeightPercent: height);

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        var sample = Sample;
        var pane = PreviewBounds(sample);
        if (pane.Width < 24 || pane.Height < 42)
            return;

        var background = TryFindResource("SettingsPreviewLeft") as Brush ?? SystemColors.ControlBrush;
        var surface = TryFindResource("SettingsSurface") as Brush ?? SystemColors.WindowBrush;
        var border = TryFindResource("SettingsBorder") as Brush ?? SystemColors.ControlDarkBrush;
        var accent = TryFindResource("SettingsFocus") as Brush ?? SystemColors.HighlightBrush;
        var text = TryFindResource("SettingsText") as Brush ?? SystemColors.WindowTextBrush;
        var muted = TryFindResource("SettingsMuted") as Brush ?? SystemColors.GrayTextBrush;
        var outline = new Pen(border, 1);
        double width = pane.Width, height = pane.Height;
        double scale = width / sample.Width;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        void Label(string value, Point position, Brush brush, double size, double maxWidth, Typeface face, bool center = false)
        {
            if (maxWidth < 1)
                return;
            var label = new FormattedText(value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, brush, dpi)
            {
                MaxTextWidth = maxWidth,
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis,
                TextAlignment = center ? TextAlignment.Center : TextAlignment.Left
            };
            drawing.DrawText(label, position);
        }

        drawing.DrawRoundedRectangle(background, outline, new Rect(.5, .5, ActualWidth - 1, ActualHeight - 1), 12, 12);
        Label("文件夹面板预览", new(16, 12), text, 13, ActualWidth - 32, headingFace);
        int rows = Math.Max(1, (int)Math.Floor((sample.Height - FolderPanelPlacement.ChromeHeight) / sample.RowHeight));
        if (ActualWidth >= 245)
            Label($"{sample.Columns} 列 · {rows} 行", new(ActualWidth - 99, 13), muted, 12, 83, textFace);

        drawing.DrawRoundedRectangle(surface, outline, pane, 8, 8);
        drawing.PushClip(new RectangleGeometry(pane, 8, 8));
        double headerHeight = 28;
        Label("项目资料", new(pane.Left + 10, pane.Top + 6), text, 13, width - 28, headingFace);
        if (width > 118)
            Label("\uE838", new(pane.Right - 22, pane.Top + 8), muted, 12, 16, symbolFace);
        if (width >= 128 && height - 54 >= rows * 24)
        {
            var search = new Rect(pane.Left + 9, pane.Top + 28, width - 18, 20);
            drawing.DrawRoundedRectangle(surface, outline, search, 4, 4);
            Label("筛选当前文件夹", new(search.Left + 7, search.Top + 2), muted, 11, search.Width - 12, textFace);
            headerHeight = 54;
        }
        drawing.DrawLine(outline, new(pane.Left, pane.Top + headerHeight), new(pane.Right, pane.Top + headerHeight));

        double contentHeight = Math.Max(0, height - headerHeight - 7);
        double cell = Math.Max(1, (width - 16) / sample.Columns);
        double slot = contentHeight / rows;
        double labelSize = Math.Clamp(slot * .28, 8, 11);
        double icon = Math.Min(Math.Clamp(sample.IconSize * scale, 12, Math.Max(12, Math.Min(cell - 6, 44))),
            Math.Max(4, slot - labelSize - 6));
        drawing.PushClip(new RectangleGeometry(new(pane.Left + 6, pane.Top + headerHeight, Math.Max(0, width - 12), contentHeight)));
        for (int row = 0; row < rows; row++)
        {
            for (int column = 0; column < sample.Columns; column++)
            {
                var x = pane.Left + 6 + column * cell;
                var y = pane.Top + headerHeight + row * slot + 3;
                int index = row * sample.Columns + column;
                if (index == 1 && cell > 26 && slot > 28)
                    drawing.DrawRoundedRectangle(background, null, new Rect(x + 2, y - 1, cell - 4, slot - 3), 5, 5);
                bool isFolder = index % 3 == 0;
                if ((isFolder ? folderIcon : documentIcon) is { } graphic)
                {
                    drawing.DrawRoundedRectangle(background, null,
                        new Rect(x + (cell - icon) / 2 - 2, y - 1, icon + 4, icon + 2), 3, 3);
                    drawing.DrawImage(graphic, new Rect(x + (cell - icon) / 2, y, icon, icon));
                }
                else
                    Label(isFolder ? "\uE8B7" : "\uE8A5", new(x, y), accent, icon, cell, symbolFace, center: true);
                if (slot >= 18)
                    Label(sampleNames[index % sampleNames.Length], new(x + 1, y + icon), text, labelSize, cell - 2, textFace, center: true);
            }
        }
        drawing.Pop();
        drawing.DrawRoundedRectangle(muted, null, new Rect(pane.Right - 4, pane.Top + headerHeight + 4, 2,
            Math.Max(1, Math.Min(35, contentHeight / 3))), 1, 1);
        drawing.Pop();
    }
}
