using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using QingzhouDock.Configuration;

namespace QingzhouDock.Dock;

internal sealed partial class DockWindow
{
    private int firstAnimatedSlot = -1;
    private int lastAnimatedSlot = -1;
    private double? pointerTarget;
    private double pointerPosition;
    private double pointerStrength;
    private bool motionSubscribed;
    private TimeSpan? lastMotionFrame;
    private Grid? clickVisual;
    private long clickStarted;
    private double clickStartLift;

    private bool MotionEnabled => !effective.Behavior.ReduceMotion && SystemParameters.ClientAreaAnimation;
    private double MotionMagnification => Math.Clamp(effective.Layout.Magnification, 1, 2);

    private static TransformGroup CreateMotionTransform()
    {
        var group = new TransformGroup();
        group.Children.Add(new MatrixTransform());
        group.Children.Add(new TranslateTransform());
        return group;
    }

    private void UpdatePointerMotion(Point position)
    {
        if (!MotionEnabled || MotionMagnification <= 1 || EditingDock || MenuOpen || slotCenters.Length == 0 || slotCenters.Length != Slots.Children.Count)
        {
            ClearPointerMotion(animate: MotionEnabled && !EditingDock);
            return;
        }

        double axis = DockGeometry.Horizontal(effective.Layout.Edge) ? position.X : position.Y;
        double target = Math.Clamp(axis, slotCenters[0], slotCenters[^1]);
        if (pointerTarget is { } previous && Math.Abs(previous - target) < .1)
            return;
        if (pointerStrength == 0)
            pointerPosition = target;
        pointerTarget = target;
        StartMotionFrames();
    }

    private void ClearPointerMotion(bool animate = true)
    {
        pointerTarget = null;
        if (animate && MotionEnabled)
        {
            if (pointerStrength > 0)
                StartMotionFrames();
            return;
        }

        pointerStrength = 0;
        ResetPointerTransforms();
        ClearClickMotion();
        StopMotionFrames();
    }

    private void StartMotionFrames()
    {
        if (motionSubscribed)
            return;
        motionSubscribed = true;
        CompositionTarget.Rendering += RenderMotionFrame;
    }

    private void StopMotionFrames()
    {
        if (!motionSubscribed)
            return;
        CompositionTarget.Rendering -= RenderMotionFrame;
        motionSubscribed = false;
        lastMotionFrame = null;
    }

    private void RenderMotionFrame(object? sender, EventArgs args)
    {
        // Coalesce mouse input into one visual update per rendered frame.
        var time = ((RenderingEventArgs)args).RenderingTime;
        if (lastMotionFrame == time)
            return;
        double seconds = lastMotionFrame is { } last ? Math.Clamp((time - last).TotalSeconds, 0, .1) : 1d / 60;
        lastMotionFrame = time;
        double strengthTarget = pointerTarget.HasValue ? 1 : 0;
        double positionTarget = pointerTarget ?? pointerPosition;
        // Track pointer distance so icons of different widths respond at the same pace.
        pointerPosition = Approach(pointerPosition, positionTarget, 1 - Math.Exp(-seconds / .030), .12);
        pointerStrength = Approach(pointerStrength, strengthTarget, 1 - Math.Exp(-seconds / .035), .006);
        bool moving = pointerPosition != positionTarget || pointerStrength != strengthTarget;

        if (pointerStrength > 0)
            RenderPointerTransforms();
        else
            ResetPointerTransforms();
        DrawClickMotion();
        if (!moving && clickVisual is null)
            StopMotionFrames();
    }

    private static double Approach(double current, double target, double blend, double tolerance) => Math.Abs(current - target) <= tolerance
        ? target : current + (target - current) * blend;

    private void RenderPointerTransforms()
    {
        bool horizontal = DockGeometry.Horizontal(effective.Layout.Edge);
        double offset = horizontal ? Viewport.HorizontalOffset : Viewport.VerticalOffset;
        double length = horizontal ? Viewport.ViewportWidth : Viewport.ViewportHeight;
        int first = Math.Max(0, (int)Math.Floor(DockPointerMotion.Position(offset - 2 * iconClearance, slotCenters)) - 2);
        int last = Math.Min(slotCenters.Length - 1,
            (int)Math.Ceiling(DockPointerMotion.Position(offset + length + iconClearance, slotCenters)) + 2);
        for (int index = firstAnimatedSlot; index >= 0 && index <= lastAnimatedSlot; index++)
            if (index < first || index > last)
                SetPointerTransform(index, 1, 0, 0);

        double growth = (MotionMagnification - 1) * pointerStrength;
        double pointerIndex = DockPointerMotion.Position(pointerPosition, slotCenters);
        Span<double> weights = stackalloc double[DockPointerMotion.WeightBufferSize];
        Span<double> growthBefore = stackalloc double[DockPointerMotion.WeightBufferSize + 1];
        var profile = new DockPointerMotion.HoverProfile(pointerIndex, slotSizes, weights, growthBefore);
        for (int index = first; index <= last; index++)
        {
            double weight = profile.WeightAt(index);
            SetPointerTransform(index, 1 + growth * weight,
                profile.ShiftAt(index) * growth,
                weight * (slotSizes[index] * growth / 2 + DockPointerMotion.HoverLift * pointerStrength));
        }
        firstAnimatedSlot = first;
        lastAnimatedSlot = last;
    }

    private void ResetPointerTransforms()
    {
        for (int index = firstAnimatedSlot; index >= 0 && index <= lastAnimatedSlot && index < Slots.Children.Count; index++)
            SetPointerTransform(index, 1, 0, 0);
        firstAnimatedSlot = lastAnimatedSlot = -1;
    }

    private void SetPointerTransform(int index, double scale, double along, double lift)
    {
        var icon = (Grid)((Button)Slots.Children[index]).Content;
        var transform = (TransformGroup)icon.RenderTransform;
        var motion = (MatrixTransform)transform.Children[0];
        var position = Movement(along, lift);
        var matrix = new Matrix(scale, 0, 0, scale, position.X, position.Y);
        if (motion.Matrix != matrix)
            motion.Matrix = matrix;
        var image = (Image)icon.Children[1];
        var scaling = scale > 1.001 ? BitmapScalingMode.Linear : BitmapScalingMode.HighQuality;
        if (RenderOptions.GetBitmapScalingMode(image) != scaling)
            RenderOptions.SetBitmapScalingMode(image, scaling);
    }

    private Point Movement(double along, double inward) => effective.Layout.Edge switch
    {
        DockEdge.Top => new(along, inward),
        DockEdge.Bottom => new(along, -inward),
        DockEdge.Left => new(inward, along),
        _ => new(-inward, along)
    };

    private void PlayClickMotion(Button button)
    {
        if (!MotionEnabled || button.Content is not Grid icon)
            return;
        if (clickVisual != icon)
            ClearClickMotion();
        clickVisual = icon;
        var previous = ClickOffset(icon);
        clickStartLift = Math.Abs(previous.X + previous.Y);
        clickStarted = Stopwatch.GetTimestamp();
        StartMotionFrames();
    }

    private void DrawClickMotion()
    {
        if (clickVisual is not { } icon)
            return;
        double elapsed = Stopwatch.GetElapsedTime(clickStarted).TotalMilliseconds;
        if (elapsed >= 185)
        {
            ClearClickMotion();
            return;
        }
        double phase = elapsed <= 62 ? elapsed / 62 : (185 - elapsed) / 123;
        double eased = (1 - Math.Cos(Math.PI * phase)) / 2;
        double start = elapsed <= 62 ? clickStartLift : 0;
        SetClickOffset(icon, Movement(0, start + (DockPointerMotion.ClickLift - start) * eased));
    }

    private void ClearClickMotion()
    {
        if (clickVisual is { } icon)
            SetClickOffset(icon, default);
        clickVisual = null;
    }

    private static void SetClickOffset(Grid icon, Point position)
    {
        var offset = ClickOffset(icon);
        offset.X = position.X;
        offset.Y = position.Y;
    }

    private static TranslateTransform ClickOffset(Grid icon) => (TranslateTransform)((TransformGroup)icon.RenderTransform).Children[1];
}
