namespace QingzhouDock.Dock;

internal static class DockPointerMotion
{
    private const double Radius = 2.2;
    internal const int WeightBufferSize = (int)(2 * Radius) + 1;
    internal const double HoverLift = 5;
    internal const double ClickLift = 3;

    internal static double TrackingTime(double distance) => Math.Max(.005, .014 / (1 + distance / 24));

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

    internal readonly ref struct HoverProfile
    {
        private readonly int first;
        private readonly ReadOnlySpan<double> weights;
        private readonly ReadOnlySpan<double> growthBefore;
        private readonly double pivot;

        internal HoverProfile(double pointer, double[] sizes, Span<double> weightsBuffer, Span<double> growthBuffer)
        {
            first = Math.Max(0, (int)Math.Ceiling(pointer - Radius));
            int last = Math.Min(sizes.Length - 1, (int)Math.Floor(pointer + Radius));
            int count = last - first + 1;
            weights = weightsBuffer[..count];
            growthBefore = growthBuffer[..(count + 1)];
            growthBuffer[0] = 0;
            for (int index = 0; index < count; index++)
            {
                double weight = Weight(pointer, first + index);
                weightsBuffer[index] = weight;
                growthBuffer[index + 1] = growthBuffer[index] + sizes[first + index] * weight;
            }

            // Keep the point beneath the cursor stationary as the row expands around it.
            int left = (int)Math.Floor(pointer);
            pivot = 0;
            double leftCenter = CenterGrowth(left);
            pivot = leftCenter + (CenterGrowth(Math.Min(left + 1, sizes.Length - 1)) - leftCenter) * (pointer - left);
        }

        internal double WeightAt(int index)
        {
            int relative = index - first;
            return (uint)relative < (uint)weights.Length ? weights[relative] : 0;
        }

        internal double ShiftAt(int index) => CenterGrowth(index) - pivot;

        private double CenterGrowth(int index)
        {
            int relative = index - first;
            if (relative < 0)
                return 0;
            if (relative >= weights.Length)
                return growthBefore[^1];
            return (growthBefore[relative] + growthBefore[relative + 1]) / 2;
        }
    }

    internal static double RunClearance(double growth) => Math.Ceiling(growth * Radius);
    internal static double EdgeClearance(double growth, double magnification) =>
        Math.Ceiling(growth + HoverLift + magnification * ClickLift + 2);
}
