using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using QingzhouDock.Configuration;

namespace QingzhouDock.Dock;

internal sealed partial class DockWindow
{
    private const double InitialMotionStep = .008;
    private static readonly TimeSpan FallbackFrameInterval = TimeSpan.FromMilliseconds(16);
    private int firstAnimatedSlot = -1;
    private int lastAnimatedSlot = -1;
    private double? pointerTarget;
    private double pointerPosition;
    private double pointerStrength;
    private object? motionRun;
    private long lastMotionFrame;
    private Grid? clickVisual;
    private long lastClickFrame;
    private double clickElapsed;
    private double clickStartLift;

    private bool MotionEnabled => !effective.Behavior.ReduceMotion && SystemParameters.ClientAreaAnimation;
    private double MotionMagnification => Math.Clamp(effective.Layout.Magnification, 1, 2);
    private double MotionSpeed => Math.Clamp(effective.Behavior.AnimationSpeed, DockBehavior.MinimumAnimationSpeed,
        DockBehavior.MaximumAnimationSpeed) / 100;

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
        if (motionRun is not null)
            return;

        var run = new object();
        Volatile.Write(ref motionRun, run);
        lastMotionFrame = Stopwatch.GetTimestamp();
        // Put a small first step into the render already queued by the pointer input.
        RenderMotionFrame(lastMotionFrame, InitialMotionStep);
        _ = Task.Run(() => RunMotionFrames(run));
    }

    private void StopMotionFrames() => Volatile.Write(ref motionRun, null);

    private async Task RunMotionFrames(object run)
    {
        // Starting WPF's interlocked animation loop can stall the first few frames on a layered window.
        // Pace this short run with the compositor clock and keep just one update queued on the UI thread.
        try
        {
            while (ReferenceEquals(Volatile.Read(ref motionRun), run) && !Dispatcher.HasShutdownStarted)
            {
                long waitStarted = Stopwatch.GetTimestamp();
                if (!DockWindows.WaitForCompositorFrame())
                {
                    TimeSpan remaining = FallbackFrameInterval - Stopwatch.GetElapsedTime(waitStarted);
                    if (remaining > TimeSpan.Zero)
                        await Task.Delay(remaining).ConfigureAwait(false);
                }
                if (!ReferenceEquals(Volatile.Read(ref motionRun), run))
                    return;

                await Dispatcher.InvokeAsync(() => AdvanceMotionFrame(run), DispatcherPriority.Input).Task.ConfigureAwait(false);
            }
        }
        catch (TaskCanceledException) when (Dispatcher.HasShutdownStarted) { }
    }

    private void AdvanceMotionFrame(object run)
    {
        if (motionRun != run)
            return;
        long now = Stopwatch.GetTimestamp();
        double seconds = Math.Min(Stopwatch.GetElapsedTime(lastMotionFrame, now).TotalSeconds, .1);
        lastMotionFrame = now;
        RenderMotionFrame(now, seconds);
    }

    private void RenderMotionFrame(long now, double seconds)
    {
        double speed = MotionSpeed;
        seconds *= speed;
        double strengthTarget = pointerTarget.HasValue ? 1 : 0;
        double positionTarget = pointerTarget ?? pointerPosition;
        double previousPosition = pointerPosition;
        double previousStrength = pointerStrength;
        // Track pointer distance so icons of different widths respond at the same pace.
        pointerPosition = Approach(pointerPosition, positionTarget, 1 - Math.Exp(-seconds / .030), .12);
        pointerStrength = Approach(pointerStrength, strengthTarget, 1 - Math.Exp(-seconds / .035), .006);
        bool moving = pointerPosition != positionTarget || pointerStrength != strengthTarget;

        if (pointerStrength == 0)
            ResetPointerTransforms();
        else if (pointerPosition != previousPosition || pointerStrength != previousStrength)
            RenderPointerTransforms();
        DrawClickMotion(now, speed);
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
        lastClickFrame = Stopwatch.GetTimestamp();
        double speed = MotionSpeed;
        clickElapsed = InitialMotionStep * 1000 * speed;
        DrawClickMotion(lastClickFrame, speed);
        StartMotionFrames();
    }

    private void DrawClickMotion(long now, double speed)
    {
        if (clickVisual is not { } icon)
            return;
        clickElapsed += Stopwatch.GetElapsedTime(lastClickFrame, now).TotalMilliseconds * speed;
        lastClickFrame = now;
        if (clickElapsed >= 185)
        {
            ClearClickMotion();
            return;
        }
        double phase = clickElapsed <= 62 ? clickElapsed / 62 : (185 - clickElapsed) / 123;
        double eased = (1 - Math.Cos(Math.PI * phase)) / 2;
        double start = clickElapsed <= 62 ? clickStartLift : 0;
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
