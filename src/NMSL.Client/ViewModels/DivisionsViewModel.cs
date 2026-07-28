using System.Collections.ObjectModel;
using System.Windows.Media;
using NMSL.Client.Common;

namespace NMSL.Client.ViewModels;

/// <summary>One ladder band on the Divisions tab (mirrors server <c>Divisions</c>).</summary>
public sealed class DivisionRow
{
    public string Name { get; init; } = "";
    public string EloRange { get; init; } = "";
    public string TimeCap { get; init; } = "";
    public string ZoneTheme { get; init; } = "";
    public string Blurb { get; init; } = "";
    public bool IsPlayerDivision { get; init; }
    public Brush Accent { get; init; } = Theme.Muted;
}

/// <summary>
/// Static, richly designed description of the ranked ladder bands.
/// Values must stay in sync with <c>NMSL.Server.Core.Rating.Divisions</c>
/// (server is authoritative for live Elo → name / time-cap assignment).
/// </summary>
public sealed class DivisionsViewModel : ObservableObject
{
    private string _playerDivision = "—";
    private string _playerElo = "—";
    private string _playerCap = "—";
    private string _restrictedNote = "";

    public DivisionsViewModel()
    {
        // Build static table once; player highlight updates via SetPlayerContext.
        RebuildRows(playerElo: null, banned: false);
    }

    public ObservableCollection<DivisionRow> Rows { get; } = new();

    public string PlayerDivision
    {
        get => _playerDivision;
        private set => Set(ref _playerDivision, value);
    }

    public string PlayerElo
    {
        get => _playerElo;
        private set => Set(ref _playerElo, value);
    }

    public string PlayerCap
    {
        get => _playerCap;
        private set => Set(ref _playerCap, value);
    }

    public string RestrictedNote
    {
        get => _restrictedNote;
        private set
        {
            if (Set(ref _restrictedNote, value))
                OnPropertyChanged(nameof(HasRestrictedNote));
        }
    }

    public bool HasRestrictedNote => !string.IsNullOrEmpty(_restrictedNote);

    public string IntroTitle => "Mountain Divisions";

    public string IntroBody =>
        "Your ranked Elo places you on a band of the mountain. Higher divisions "
        + "mean tighter session time caps in duels and speedruns — the window you "
        + "have to post a finish (and freely soft-reset with Ctrl+R) shrinks as you climb. "
        + "In a duel, the match uses the stricter of the two players' caps. "
        + "The first player to summit becomes a spectator until the other finishes; "
        + "the faster final attempt time wins.";

    public string RulesTitle => "Competitive rules";

    public string RulesBody =>
        "• Win by best finish time (not first across the line alone).\n"
        + "• First finisher spectates the opponent live — no vanilla credits/cutscene.\n"
        + "• Ctrl+R resets your attempt (timer + spawn) without resetting the session cap.\n"
        + "• If neither finishes before the cap, highest altitude wins; one finish beats a DNF.\n"
        + "• Restricted (banned) accounts show as ccfst and may only play vs bots.";

    /// <summary>Refresh the "you are here" highlight from the live profile.</summary>
    public void SetPlayerContext(int elo, string divisionDisplay, bool banned)
    {
        PlayerElo = elo.ToString();
        PlayerDivision = string.IsNullOrWhiteSpace(divisionDisplay) ? NameFor(elo) : divisionDisplay;
        PlayerCap = FormatCap(CompetitiveTimeLimitSec(elo));
        RestrictedNote = banned
            ? "Your account is restricted (ccfst): ranked queue is blocked; bot duels only."
            : "";
        RebuildRows(elo, banned);
    }

    private void RebuildRows(int? playerElo, bool banned)
    {
        Rows.Clear();
        // Keep in lockstep with Server.Core.Rating.Divisions.Table + CompetitiveTimeLimitSec.
        Add("Chimney", 0, 999, 30, "Base of Devil's Chimney — learning the pot.", playerElo, banned, Theme.Muted);
        Add("Furniture", 1000, 1199, 30, "Furniture Land — first real climbs and resets.", playerElo, banned, Theme.Muted);
        Add("Orange", 1200, 1399, 25, "Orange Hell — pace starts to matter.", playerElo, banned, Theme.Warn);
        Add("Anvil", 1400, 1599, 20, "Anvil / bucket approaches — consistent mid-mountain.", playerElo, banned, Theme.Warn);
        Add("Tower", 1600, 1799, 15, "The Tower — long clean routes under pressure.", playerElo, banned, Theme.Accent);
        Add("Space", 1800, 1999, 10, "Outer Space approaches — elite pace required.", playerElo, banned, Theme.Accent);
        Add("Blastbolt", 2000, null, 5, "Summit tier — five-minute sessions only.", playerElo, banned, Theme.Good);
    }

    private void Add(
        string name, int minElo, int? maxElo, int capMin, string blurb,
        int? playerElo, bool banned, Brush accent)
    {
        bool isHere = !banned
                      && playerElo is int e
                      && e >= minElo
                      && (maxElo == null || e <= maxElo.Value);
        string range = maxElo == null
            ? minElo.ToString() + "+"
            : minElo + " – " + maxElo;
        Rows.Add(new DivisionRow
        {
            Name = name,
            EloRange = range,
            TimeCap = capMin + " min",
            ZoneTheme = name,
            Blurb = blurb,
            IsPlayerDivision = isHere,
            Accent = isHere ? Theme.Accent : accent,
        });
    }

    // ---- mirrors of server Divisions (display only; server decides live) ----

    private static string NameFor(int elo)
    {
        if (elo >= 2000) return "Blastbolt";
        if (elo >= 1800) return "Space";
        if (elo >= 1600) return "Tower";
        if (elo >= 1400) return "Anvil";
        if (elo >= 1200) return "Orange";
        if (elo >= 1000) return "Furniture";
        return "Chimney";
    }

    private static int CompetitiveTimeLimitSec(int elo)
    {
        if (elo < 1200) return 30 * 60;
        if (elo < 1400) return 25 * 60;
        if (elo < 1600) return 20 * 60;
        if (elo < 1800) return 15 * 60;
        if (elo < 2000) return 10 * 60;
        return 5 * 60;
    }

    private static string FormatCap(int sec)
    {
        int min = sec / 60;
        return min + " minute" + (min == 1 ? "" : "s");
    }
}
