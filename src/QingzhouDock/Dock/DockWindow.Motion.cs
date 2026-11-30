using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using QingzhouDock.Configuration;

namespace QingzhouDock.Dock;

internal sealed partial class DockWindow
{
    private int firstAnimatedSlot = -1;
    private int lastAnimatedSlot = -1;
    private double lastPointerAxis = double.NaN;

    private bool MotionEnabled => !effective.Behavior.ReduceMotion && SystemParameters.ClientAreaAnimation;
    private double MotionMagnification => Math.Clamp(effective.Layout.Magnification, 1, 2);

    private static TransformGroup CreateMotionTransform()
    {
        var group = new TransformGroup();
        group.Children.Add(new ScaleTransform());
        group.Children.Add(new TranslateTransform());
        return group;
    }

    private void UpdatePointerMotion(Point position)
    {
        if (!MotionEnabled || EditingDock || MenuOpen || Slots.Children.Count == 0)
        {
            ClearPointerMotion(animate: false);
            return;
        }

        bool horizontal = DockGeometry.Horizontal(effective.Layout.Edge);
        double axis = horizontal ? position.X : position.Y;
        if (Math.Abs(axis - lastPointerAxis) < 0.15)
            return;
        lastPointerAxis = axis;
        double pitch = slotSize + spacing;
        double pointer = Math.Clamp((axis - slotSize / 2) / pitch, 0, Slots.Children.Count - 1);
        double offset = horizontal ? Viewport.HorizontalOffset : Viewport.VerticalOffset;
        double visibleLength = horizontal ? Viewport.ViewportWidth : Viewport.ViewportHeight;
        int buffer = (int)Math.Ceiling(iconClearance / pitch) + 2;
        int first = Math.Clamp((int)Math.Floor((offset - iconClearance) / pitch) - buffer, 0, Slots.Children.Count - 1);
        int last = Math.Clamp((int)Math.Ceiling((offset + visibleLength) / pitch) + buffer, first, Slots.Children.Count - 1);
        bool entering = firstAnimatedSlot < 0;
        for (int index = firstAnimatedSlot; index >= 0 && index <= lastAnimatedSlot; index++)
            if (index < first || index > last)
                ApplyPointerTransform((Button)Slots.Children[index], 1, 0, 0, 0);

        double growth = slotSize * (MotionMagnification - 1);
        for (int index = first; index <= last; index++)
        {
            double weight = DockPointerMotion.Weight(pointer, index);
            double scale = 1 + (MotionMagnification - 1) * weight;
            double tangential = DockPointerMotion.Shift(pointer, index, Slots.Children.Count, growth);
            double lift = weight * (growth / 2 + DockPointerMotion.HoverLift);
            ApplyPointerTransform((Button)Slots.Children[index], scale, tangential, lift, entering ? 110 : 0);
            Panel.SetZIndex((Button)Slots.Children[index], (int)(weight * 100));
        }
        firstAnimatedSlot = first;
        lastAnimatedSlot = last;
    }

    private void ClearPointerMotion(bool animate = true)
    {
        for (int index = firstAnimatedSlot; index >= 0 && index <= lastAnimatedSlot && index < Slots.Children.Count; index++)
        {
            var button = (Button)Slots.Children[index];
            ApplyPointerTransform(button, 1, 0, 0, animate && MotionEnabled ? 150 : 0);
            Panel.SetZIndex(button, 0);
        }
        firstAnimatedSlot = lastAnimatedSlot = -1;
        lastPointerAxis = double.NaN;
    }

    private void ApplyPointerTransform(Button button, double scale, double along, double lift, int duration)
    {
        var group = (TransformGroup)button.RenderTransform;
        var size = (ScaleTransform)group.Children[0];
        var offset = (TranslateTransform)group.Children[1];
        Point position = Movement(along, lift);
        SetMotion(size, ScaleTransform.ScaleXProperty, scale, duration);
        SetMotion(size, ScaleTransform.ScaleYProperty, scale, duration);
        SetMotion(offset, TranslateTransform.XProperty, position.X, duration);
        SetMotion(offset, TranslateTransform.YProperty, position.Y, duration);
    }

    private Point Movement(double along, double inward) => effective.Layout.Edge switch
    {
        DockEdge.Top => new(along, inward),
        DockEdge.Bottom => new(along, -inward),
        DockEdge.Left => new(inward, along),
        _ => new(-inward, along)
    };

    private static void SetMotion(Animatable target, DependencyProperty property, double value, int duration)
    {
        var current = (double)target.GetValue(property);
        if (Math.Abs(current - value) < 0.001 && (double)target.GetAnimationBaseValue(property) == value)
            return;

        target.BeginAnimation(property, null);
        target.SetValue(property, value);
        if (duration > 0 && Math.Abs(current - value) >= 0.001)
            target.BeginAnimation(property, new DoubleAnimation(current, value, TimeSpan.FromMilliseconds(duration))
            {
                FillBehavior = FillBehavior.Stop,
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            });
    }

    private void PlayClickMotion(Button button)
    {
        if (!MotionEnabled || button.Content is not FrameworkElement { RenderTransform: TransformGroup group })
            return;

        var size = (ScaleTransform)group.Children[0];
        var offset = (TranslateTransform)group.Children[1];
        Point position = Movement(0, DockPointerMotion.ClickLift);
        Pulse(size, ScaleTransform.ScaleXProperty, 1, DockPointerMotion.ClickScale);
        Pulse(size, ScaleTransform.ScaleYProperty, 1, DockPointerMotion.ClickScale);
        Pulse(offset, TranslateTransform.XProperty, 0, position.X);
        Pulse(offset, TranslateTransform.YProperty, 0, position.Y);
    }

    private static void Pulse(Animatable target, DependencyProperty property, double rest, double peak)
    {
        if (rest == peak)
            return;
        var transition = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        transition.KeyFrames.Add(new LinearDoubleKeyFrame((double)target.GetValue(property), KeyTime.FromTimeSpan(TimeSpan.Zero)));
        transition.KeyFrames.Add(new EasingDoubleKeyFrame(peak, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(75)),
            new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        transition.KeyFrames.Add(new EasingDoubleKeyFrame(rest, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(205)),
            new QuadraticEase { EasingMode = EasingMode.EaseInOut }));
        target.BeginAnimation(property, transition);
    }
}
