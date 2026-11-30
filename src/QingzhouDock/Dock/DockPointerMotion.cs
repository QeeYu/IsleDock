namespace QingzhouDock.Dock;

internal static class DockPointerMotion
{
    private const double Radius = 2.2;
    internal const double HoverLift = 5;
    internal const double ClickLift = 3;

    internal static double Weight(double pointerIndex, int index)
    {
        var distance = Math.Abs(pointerIndex - index);
        return distance >= Radius ? 0 : (1 + Math.Cos(Math.PI * distance / Radius)) / 2;
    }

    internal static double Position(double axis, double[] centers)
    {
        int index = Array.BinarySearch(centers, axis);
        if (index >= 0)
            return index;
        int next = ~index;
        if (next == 0 || next == centers.Length)
            return Math.Clamp(next, 0, centers.Length - 1);
        return next - 1 + (axis - centers[next - 1]) / (centers[next] - centers[next - 1]);
    }

    // Keep the point beneath the cursor stationary as the row expands around it.
    internal static double Shift(double pointerIndex, int index, double[] sizes, double growthFactor)
    {
        var left = (int)Math.Floor(pointerIndex);
        var right = Math.Min(left + 1, sizes.Length - 1);
        double fraction = pointerIndex - left;
        double pivot = GrowthBefore(pointerIndex, left, sizes) * (1 - fraction) +
            GrowthBefore(pointerIndex, right, sizes) * fraction;
        return growthFactor * (GrowthBefore(pointerIndex, index, sizes) - pivot);
    }

    private static double GrowthBefore(double pointerIndex, int index, double[] sizes)
    {
        int start = Math.Max(0, (int)Math.Ceiling(pointerIndex - Radius));
        int end = Math.Min(index, Math.Min(sizes.Length - 1, (int)Math.Floor(pointerIndex + Radius)));
        double growth = 0;
        for (int item = start; item <= end; item++)
            growth += sizes[item] * Weight(pointerIndex, item) * (item == index ? 0.5 : 1);
        return growth;
    }

    internal static double RunClearance(double growth) => Math.Ceiling(growth * Radius);
    internal static double EdgeClearance(double growth, double magnification) =>
        Math.Ceiling(growth + HoverLift + magnification * ClickLift + 2);
}
