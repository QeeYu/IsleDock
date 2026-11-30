namespace QingzhouDock.Dock;

internal static class DockPointerMotion
{
    private const double Radius = 2.2;
    internal const double HoverLift = 5;
    internal const double ClickLift = 4;
    internal const double ClickScale = 1.055;

    internal static double Weight(double pointerIndex, int index)
    {
        var distance = Math.Abs(pointerIndex - index);
        return distance >= Radius ? 0 : (1 + Math.Cos(Math.PI * distance / Radius)) / 2;
    }

    // Keep the point beneath the cursor stationary as the row expands around it.
    internal static double Shift(double pointerIndex, int index, int count, double maximumGrowth)
    {
        var left = (int)Math.Floor(pointerIndex);
        var right = Math.Min(left + 1, count - 1);
        double fraction = pointerIndex - left;
        double pivot = GrowthBefore(pointerIndex, left, count) * (1 - fraction) +
            GrowthBefore(pointerIndex, right, count) * fraction;
        return maximumGrowth * (GrowthBefore(pointerIndex, index, count) - pivot);
    }

    private static double GrowthBefore(double pointerIndex, int index, int count)
    {
        int start = Math.Max(0, (int)Math.Ceiling(pointerIndex - Radius));
        int end = Math.Min(index, Math.Min(count - 1, (int)Math.Floor(pointerIndex + Radius)));
        double growth = 0;
        for (int item = start; item <= end; item++)
            growth += Weight(pointerIndex, item) * (item == index ? 0.5 : 1);
        return growth;
    }

    internal static double RunClearance(double growth) => Math.Ceiling(growth * Radius + 5);
    internal static double EdgeClearance(double growth) => Math.Ceiling(growth + HoverLift + ClickLift + 4);
}
