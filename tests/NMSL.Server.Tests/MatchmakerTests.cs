using NMSL.Server.Core;
using Xunit;

namespace NMSL.Server.Tests;

public class MatchmakerTests
{
    private const long T0 = 1_700_000_000_000;

    private static QueueEntry E(long id, int elo, long queuedAt = T0)
        => new(id, "p" + id, elo, queuedAt);

    [Theory]
    [InlineData(0, 100)]
    [InlineData(9, 100)]
    [InlineData(10, 150)]
    [InlineData(19, 150)]
    [InlineData(30, 250)]
    [InlineData(60, 400)]
    public void Window_WidensEveryTenSeconds(int waitSec, int expected)
        => Assert.Equal(expected, Matchmaker.WindowFor(waitSec));

    [Fact]
    public void CloseElo_PairsImmediately()
    {
        var mm = new Matchmaker();
        mm.Add(E(1, 1000));
        mm.Add(E(2, 1080));
        var pairs = mm.FindPairs(T0);
        var pair = Assert.Single(pairs);
        Assert.Equal(1, pair.A.PlayerId);
        Assert.Equal(2, pair.B.PlayerId);
        Assert.Equal(0, mm.Count);
    }

    [Fact]
    public void WideGap_WaitsForWindowToWiden()
    {
        var mm = new Matchmaker();
        mm.Add(E(1, 1000));
        mm.Add(E(2, 1250)); // diff 250 needs a 30s wait: 100 + 50*3
        Assert.Empty(mm.FindPairs(T0));
        Assert.Empty(mm.FindPairs(T0 + 29_000));
        Assert.Single(mm.FindPairs(T0 + 30_000));
        Assert.Equal(0, mm.Count);
    }

    [Fact]
    public void ClosestElo_IsPreferred()
    {
        var mm = new Matchmaker();
        mm.Add(E(1, 1000, T0));         // oldest, seeded first
        mm.Add(E(2, 1080, T0 + 100));
        mm.Add(E(3, 1010, T0 + 200));
        var pairs = mm.FindPairs(T0 + 1000);
        var pair = Assert.Single(pairs);
        Assert.Equal(1, pair.A.PlayerId);
        Assert.Equal(3, pair.B.PlayerId); // 1010 is closer to 1000 than 1080
        var left = Assert.Single(mm.Entries);
        Assert.Equal(2, left.PlayerId);
    }

    [Fact]
    public void FourPlayers_FormTwoPairs()
    {
        var mm = new Matchmaker();
        mm.Add(E(1, 1000));
        mm.Add(E(2, 1020));
        mm.Add(E(3, 1500));
        mm.Add(E(4, 1520));
        var pairs = mm.FindPairs(T0);
        Assert.Equal(2, pairs.Count);
        Assert.Equal(0, mm.Count);
        Assert.Contains(pairs, p => p.A.PlayerId == 1 && p.B.PlayerId == 2);
        Assert.Contains(pairs, p => p.A.PlayerId == 3 && p.B.PlayerId == 4);
    }

    [Fact]
    public void LongerWaitOfThePair_DrivesTheWindow()
    {
        var mm = new Matchmaker();
        mm.Add(E(1, 1000, T0));              // waited 30s at evaluation
        mm.Add(E(2, 1250, T0 + 29_000));     // just joined
        // Window from the older entry's wait (30s) is 250 -> pairable.
        Assert.Single(mm.FindPairs(T0 + 30_000));
    }

    [Fact]
    public void DuplicateAdd_IsIgnored()
    {
        var mm = new Matchmaker();
        Assert.True(mm.Add(E(1, 1000)));
        Assert.False(mm.Add(E(1, 1000)));
        Assert.Equal(1, mm.Count);
        Assert.True(mm.Remove(1));
        Assert.False(mm.Remove(1));
    }
}
