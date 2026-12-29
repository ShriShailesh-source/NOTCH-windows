namespace Island.Core.Models;

/// <summary>Where the small pet is as it goes hand over hand along an edge, back and forth.</summary>
public static class PetSwing
{
    public const double StripHeight = 18;
    public const double PawSize = 7;
    public const double HeadWidth = 26;
    public const double HeadHeight = 16;
    public const double MaxLean = 7;
    private const double PawsApart = 31; // from one paw to the other when both hold on, with the head between them
    private const double Reach = 12;
    private const double SwingSeconds = 0.8; // for both paws, 15 px a second
    private const double Dip = 3;

    /// <summary>Left edges of the paws and how far they hang down, the middle of the head, and its lean in degrees.</summary>
    public readonly record struct Pose(double LeftX, double LeftY, double RightX, double RightY, double HeadX, double Lean);

    /// <param name="width">Length of the edge. He starts in the middle of it, going right.</param>
    public static Pose At(double seconds, double width)
    {
        int reaches = Math.Max(1, (int)((width - PawsApart - PawSize) / Reach));
        double count = Math.Max(0, seconds) / SwingSeconds + reaches / 2;
        double done = Math.Floor(count);
        double part = count - done;
        double place = done % (2 * reaches);

        bool right = place < reaches;
        double from = right ? place : 2 * reaches - place;
        int way = right ? 1 : -1;

        // One paw reaches ahead, then the other catches up
        double first = Math.Min(1, part * 2);
        double second = Math.Max(0, part * 2 - 1);
        double front = (from + way * Ease(first)) * Reach;
        double back = (from + way * Ease(second)) * Reach;
        double frontY = Dip * Math.Sin(Math.PI * first);
        double backY = Dip * Math.Sin(Math.PI * second);
        double middle = (front + back + PawsApart + PawSize) / 2;

        // He swings out below the reaching paw, then back as the other one follows
        double lean = -way * MaxLean * Math.Sin(2 * Math.PI * part);

        return right
            ? new Pose(back, backY, front + PawsApart, frontY, middle, lean)
            : new Pose(front, frontY, back + PawsApart, backY, middle, lean);
    }

    private static double Ease(double t) => t * t * (3 - 2 * t);
}
