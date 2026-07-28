namespace NMSL.Server.Core.Rating;

/// <summary>
/// Ladder division names and Elo floors — server-owned. Clients only display the
/// string the server puts on <see cref="NMSL.Shared.Dto.PlayerProfile.Division"/>.
/// Banned accounts use the special display name <see cref="RestrictedDivision"/>.
/// </summary>
public static class Divisions
{
    /// <summary>Shown for banned accounts that may still log in (bot duels only).</summary>
    public const string RestrictedDivision = "ccfst";

    public static readonly (int MinElo, string Name)[] Table =
    {
        (0,    "Chimney"),
        (1000, "Furniture"),
        (1200, "Orange"),
        (1400, "Anvil"),
        (1600, "Tower"),
        (1800, "Space"),
        (2000, "Blastbolt"),
    };

    public static int IndexFor(int elo)
    {
        int index = 0;
        for (int i = 0; i < Table.Length; i++)
        {
            if (elo >= Table[i].MinElo)
                index = i;
        }
        return index;
    }

    public static string NameFor(int elo)
    {
        return Table[IndexFor(elo)].Name;
    }

    /// <summary>Division string for wire/UI: restricted accounts always get ccfst.</summary>
    public static string DisplayFor(int elo, bool banned)
        => banned ? RestrictedDivision : NameFor(elo);

    /// <summary>
    /// Competitive session time cap (seconds) from Elo.
    /// Elo &lt; 1200 → 30 min; each higher band steps down to Blastbolt = 5 min.
    /// Keep client DivisionsView display in sync.
    /// </summary>
    public static int CompetitiveTimeLimitSec(int elo)
    {
        if (elo < 1200) return 30 * 60; // Chimney + Furniture
        if (elo < 1400) return 25 * 60; // Orange
        if (elo < 1600) return 20 * 60; // Anvil
        if (elo < 1800) return 15 * 60; // Tower
        if (elo < 2000) return 10 * 60; // Space
        return 5 * 60;                  // Blastbolt
    }

    /// <summary>Shared duel cap = stricter (shorter) of the two players.</summary>
    public static int DuelTimeLimitSec(int eloA, int eloB)
        => Math.Min(CompetitiveTimeLimitSec(eloA), CompetitiveTimeLimitSec(eloB));
}
