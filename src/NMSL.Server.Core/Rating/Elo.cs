namespace NMSL.Server.Core.Rating;

/// <summary>Server-side Elo math. Not shipped to clients or the game mod.</summary>
public static class Elo
{
    public const int StartRating = 1000;
    public const int Floor = 100;

    public static double Expected(int rating, int opponentRating)
    {
        return 1.0 / (1.0 + Math.Pow(10.0, (opponentRating - rating) / 400.0));
    }

    /// <summary>Higher K while a player is calibrating.</summary>
    public static int KFor(int duelsPlayed)
    {
        return duelsPlayed < 10 ? 40 : 20;
    }

    /// <summary>
    /// Applies a result. scoreA is 1 for an A win, 0 for a loss, 0.5 for a draw.
    /// Returns the new ratings, clamped to the floor.
    /// </summary>
    public static (int newA, int newB) Apply(int ratingA, int ratingB, double scoreA, int duelsPlayedA, int duelsPlayedB)
    {
        double expectedA = Expected(ratingA, ratingB);
        double expectedB = 1.0 - expectedA;
        double scoreB = 1.0 - scoreA;
        int newA = (int)Math.Round(ratingA + KFor(duelsPlayedA) * (scoreA - expectedA));
        int newB = (int)Math.Round(ratingB + KFor(duelsPlayedB) * (scoreB - expectedB));
        return (Math.Max(Floor, newA), Math.Max(Floor, newB));
    }
}
