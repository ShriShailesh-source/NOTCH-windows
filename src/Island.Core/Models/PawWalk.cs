namespace Island.Core.Models;

/// <summary>Where the two paws are as they walk back and forth along an edge, one step at a time.</summary>
public static class PawWalk
{
    public const double PawSize = 10;
    public const double StripHeight = 14;
    private const double Gap = 16;
    private const double Stride = 18;
    private const double StepSeconds = 0.7; // for both paws, about 26 px a second
    private const double Lift = 3;

    /// <param name="width">Length of the edge. The walk starts in the middle of it, going right.</param>
    public static (double LeftX, double LeftY, double RightX, double RightY) At(double seconds, double width)
    {
        int steps = Math.Max(1, (int)((width - Gap - PawSize) / Stride));
        double count = Math.Max(0, seconds) / StepSeconds + steps / 2;
        double done = Math.Floor(count);
        double part = count - done;
        double place = done % (2 * steps);

        bool right = place < steps;
        double from = right ? place : 2 * steps - place;
        int way = right ? 1 : -1;

        // The paw in front reaches out, then the other catches up
        double first = Math.Min(1, part * 2);
        double second = Math.Max(0, part * 2 - 1);
        double front = (from + way * Ease(first)) * Stride;
        double back = (from + way * Ease(second)) * Stride;
        double frontY = Lift * Math.Sin(Math.PI * first);
        double backY = Lift * Math.Sin(Math.PI * second);

        return right
            ? (back, backY, front + Gap, frontY)
            : (front, frontY, back + Gap, backY);
    }

    private static double Ease(double t) => t * t * (3 - 2 * t);
}
