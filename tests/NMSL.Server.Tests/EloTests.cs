using NMSL.Server.Core.Rating;
using Xunit;

namespace NMSL.Server.Tests;

public class EloTests
{
    [Theory]
    [InlineData(0, 40)]
    [InlineData(5, 40)]
    [InlineData(9, 40)]
    [InlineData(10, 20)]
    [InlineData(100, 20)]
    public void KFactor_HighWhileCalibrating(int duelsPlayed, int expectedK)
        => Assert.Equal(expectedK, Elo.KFor(duelsPlayed));

    [Fact]
    public void Expected_IsSymmetric()
    {
        double e = Elo.Expected(1200, 1000);
        Assert.Equal(1.0, e + Elo.Expected(1000, 1200), 10);
        Assert.True(e > 0.5);
        Assert.Equal(0.5, Elo.Expected(1500, 1500), 10);
    }

    [Fact]
    public void Apply_EqualRatingsWin_TransfersHalfK()
    {
        var (a, b) = Elo.Apply(1000, 1000, 1.0, 0, 0);
        Assert.Equal(1020, a);
        Assert.Equal(980, b);
    }

    [Fact]
    public void Apply_Draw_EqualRatingsUnchanged()
    {
        var (a, b) = Elo.Apply(1000, 1000, 0.5, 0, 0);
        Assert.Equal(1000, a);
        Assert.Equal(1000, b);
    }

    [Fact]
    public void Apply_MixedKFactors()
    {
        // A is calibrated (K=20), B is not (K=40).
        var (a, b) = Elo.Apply(1000, 1000, 1.0, 10, 0);
        Assert.Equal(1010, a);
        Assert.Equal(980, b);
    }

    [Fact]
    public void Apply_ClampsToFloor()
    {
        var (a, _) = Elo.Apply(100, 110, 0.0, 0, 0);
        Assert.Equal(Elo.Floor, a);
    }

    [Fact]
    public void Apply_UnderdogWin_GainsMoreThanHalfK()
    {
        var (a, b) = Elo.Apply(1000, 1400, 1.0, 20, 20);
        Assert.True(a - 1000 > 10, $"underdog gained {a - 1000}");
        Assert.True(1400 - b > 10);
    }

    [Theory]
    [InlineData(100, "Chimney")]
    [InlineData(999, "Chimney")]
    [InlineData(1000, "Furniture")]
    [InlineData(1199, "Furniture")]
    [InlineData(1200, "Orange")]
    [InlineData(1400, "Anvil")]
    [InlineData(1600, "Tower")]
    [InlineData(1800, "Space")]
    [InlineData(1999, "Space")]
    [InlineData(2000, "Blastbolt")]
    [InlineData(5000, "Blastbolt")]
    public void Divisions_Boundaries(int elo, string expected)
        => Assert.Equal(expected, Divisions.NameFor(elo));

    [Fact]
    public void Divisions_Banned_DisplaysCcfst()
        => Assert.Equal(Divisions.RestrictedDivision, Divisions.DisplayFor(2000, banned: true));

    [Theory]
    [InlineData(0, 30 * 60)]
    [InlineData(1199, 30 * 60)]
    [InlineData(1200, 25 * 60)]
    [InlineData(1399, 25 * 60)]
    [InlineData(1400, 20 * 60)]
    [InlineData(1600, 15 * 60)]
    [InlineData(1800, 10 * 60)]
    [InlineData(2000, 5 * 60)]
    [InlineData(5000, 5 * 60)]
    public void CompetitiveTimeLimitSec_StepsDownByDivision(int elo, int expectedSec)
        => Assert.Equal(expectedSec, Divisions.CompetitiveTimeLimitSec(elo));

    [Fact]
    public void DuelTimeLimitSec_UsesStricterPlayer()
        => Assert.Equal(5 * 60, Divisions.DuelTimeLimitSec(1000, 2100));
}
