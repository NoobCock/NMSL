using NMSL.Server.Core;
using NMSL.Shared;
using NMSL.Shared.Protocol;
using NMSL.Shared.Replay;
using Xunit;

namespace NMSL.Server.Tests;

/// <summary>
/// Bot replay library: import validation (parse / finished / anticheat), difficulty
/// auto-derivation, promotion of existing uploads and tier-random picking.
/// </summary>
public class BotLibraryTests
{
    /// <summary>A clean 120 Hz motor tape (start TELEPORT + INPUT motors within clamps).</summary>
    internal static ReplayData CleanReplay(long timeMs, int frames = 300)
    {
        var data = new ReplayData
        {
            Header =
            {
                Version = ReplayData.CurrentVersion,
                Mode = GameMode.Speedrun,
                Player = "donor",
                TickHz = ReplayData.DefaultTickHz,
                TimeMs = timeMs,
                DurationMs = Math.Max(0, timeMs),
            },
        };
        // Climb via INPUT display track (continuous pot/tip) so bot PosUpdate
        // animates mid-climb; sparse TELEPORTs mimic soft-reset / pin samples.
        // Motors stay within vanilla clamps.
        for (int i = 0; i < frames; i++)
        {
            float y = 0.1f * i;
            float x = 0.02f * i;
            if (i == 0 || i % 60 == 0)
            {
                // ~12 u/s — under SustainedAscentUnitsPerSec (35).
                data.Frames.Add(ReplayFormatTests.MakeTeleport(
                    x, y, i % 360, x + 1f, y + 3f));
            }
            else
            {
                var input = ReplayFrame.MakeInput(
                    hingeMotor: (i % 2 == 0) ? -200f : 200f,
                    sliderMotor: 5f);
                input.PotX = x;
                input.PotY = y;
                input.PotRotDeg = i % 360;
                input.HammerX = x + 1f;
                input.HammerY = y + 3f;
                data.Frames.Add(input);
            }
        }
        return data;
    }

    internal static string WriteReplayFile(TempDir dir, string name, ReplayData data)
    {
        string path = Path.Combine(dir.Path, name);
        data.SaveFile(path);
        return path;
    }

    // ---------- difficulty bands ----------

    [Theory]
    [InlineData(0, BotDifficulty.Elite)]
    [InlineData(119_999, BotDifficulty.Elite)]
    [InlineData(120_000, BotDifficulty.Expert)]
    [InlineData(299_999, BotDifficulty.Expert)]
    [InlineData(300_000, BotDifficulty.Skilled)]
    [InlineData(719_999, BotDifficulty.Skilled)]
    [InlineData(720_000, BotDifficulty.Casual)]
    [InlineData(3_600_000, BotDifficulty.Casual)]
    public void DeriveDifficulty_Bands(long timeMs, BotDifficulty expected)
        => Assert.Equal(expected, BotLibrary.DeriveDifficulty(timeMs));

    // ---------- import ----------

    [Fact]
    public void Import_ValidSynthetic_IsAccepted_WithAutoDerivedDifficulty()
    {
        using var f = new HubFixture();
        using var dir = new TempDir();
        var replay = CleanReplay(50_000, 200);
        string path = WriteReplayFile(dir, "wr-pace.nmslrpl", replay);

        var (row, error) = f.Hub.Bots.ImportFile(path, "WR pace", "speedy");

        Assert.Null(error);
        Assert.NotNull(row);
        Assert.Equal("WR pace", row.Label);
        Assert.Equal("speedy", row.Donor);
        Assert.True(row.Enabled);
        Assert.Equal(50_000, row.TimeMs);
        Assert.Equal((byte)BotDifficulty.Elite, row.Difficulty);
        Assert.True(File.Exists(row.FilePath));

        var stored = f.Db.GetReplay(row.ReplayId);
        Assert.NotNull(stored);
        Assert.Equal("BOT", stored.Username);
        Assert.False(stored.Flagged);
    }

    [Fact]
    public void Import_LegacyRpl1Fixture_IsRejected()
    {
        using var f = new HubFixture();
        string path = ReplayValidatorTests.FixturePath("legit-53s-run.nmslrpl");
        if (!File.Exists(path))
            return;

        var (row, error) = f.Hub.Bots.ImportFile(path, "WR pace", "speedy");

        Assert.Null(row);
        Assert.Equal("legacy_rpl1", error);
    }

    [Fact]
    public void Import_DefaultLabel_IsTheFileName()
    {
        using var f = new HubFixture();
        using var dir = new TempDir();
        string path = WriteReplayFile(dir, "casual-donation.nmslrpl", CleanReplay(800_000));

        var (row, error) = f.Hub.Bots.ImportFile(path, "", "");

        Assert.Null(error);
        Assert.NotNull(row);
        Assert.Equal("casual-donation", row.Label);
        Assert.Equal((byte)BotDifficulty.Casual, row.Difficulty);
    }

    [Fact]
    public void Import_FlaggedTape_IsRejected()
    {
        using var f = new HubFixture();
        using var dir = new TempDir();
        var bad = CleanReplay(20_000, 40);
        // Inject a cheat-scale TELEPORT.
        bad.Frames[20] = ReplayFormatTests.MakeTeleport(0f, 400f, 0f, 1f, 403f);
        string path = WriteReplayFile(dir, "cheater.nmslrpl", bad);

        var (row, error) = f.Hub.Bots.ImportFile(path, "cheater", "");

        Assert.Null(row);
        Assert.NotNull(error);
        Assert.StartsWith("flagged:", error);
    }

    [Fact]
    public void Import_Unfinished_IsRejected()
    {
        using var f = new HubFixture();
        using var dir = new TempDir();
        var data = CleanReplay(10_000, 50);
        data.Header.TimeMs = -1;
        string path = WriteReplayFile(dir, "unfinished.nmslrpl", data);

        var (row, error) = f.Hub.Bots.ImportFile(path, "x", "");
        Assert.Null(row);
        Assert.Equal("unfinished", error);
    }

    [Fact]
    public void PickRandom_ReturnsEnabledTier()
    {
        using var f = new HubFixture();
        using var dir = new TempDir();
        WriteReplayFile(dir, "a.nmslrpl", CleanReplay(800_000));
        f.Hub.Bots.ImportFile(Path.Combine(dir.Path, "a.nmslrpl"), "casual", "", BotDifficulty.Casual);
        var pick = f.Hub.Bots.PickRandom(BotDifficulty.Casual);
        Assert.NotNull(pick);
        Assert.Equal((byte)BotDifficulty.Casual, pick.Difficulty);
    }
}
