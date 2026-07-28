using NMSL.Server.Core;
using NMSL.Shared;
using NMSL.Shared.Replay;
using Xunit;

namespace NMSL.Server.Tests;

public class ReplayValidatorTests
{
    internal static string FixturePath(string name)
        => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    /// <summary>
    /// Legacy RPL1 fixtures are no longer parseable; kept on disk as historical evidence only.
    /// </summary>
    [Fact]
    public void LegacyFixtures_AreRejectedAsRpl1()
    {
        foreach (var name in new[] { "teleported-16s-run.nmslrpl", "legit-53s-run.nmslrpl" })
        {
            string path = FixturePath(name);
            if (!File.Exists(path))
                continue;
            byte[] gz = File.ReadAllBytes(path);
            Assert.Equal("legacy_rpl1", ReplayStore.Validate(gz));
            Assert.Throws<InvalidDataException>(() => ReplayData.LoadFile(path));
        }
    }

    private static ReplayData Track(int frames, Func<int, ReplayFrame> frame)
    {
        var data = new ReplayData
        {
            Header =
            {
                Version = ReplayData.CurrentVersion,
                Mode = GameMode.Speedrun,
                Player = "synthetic",
                TickHz = ReplayData.DefaultTickHz,
                TimeMs = frames * 8,
                DurationMs = frames * 8,
            },
        };
        for (int i = 0; i < frames; i++)
            data.Frames.Add(frame(i));
        return data;
    }

    private static ReplayFrame TeleportAt(float x, float y, float rot = 10f, float? hx = null, float? hy = null)
        => ReplayFormatTests.MakeTeleport(x, y, rot, hx ?? x + 1f, hy ?? y + 3f);

    private static ReplayFrame Input(float hj = 0f, float sj = 0f)
        => ReplayFrame.MakeInput(hj, sj);

    [Fact]
    public void LateralTeleport_IsFlagged()
    {
        var data = Track(20, i =>
        {
            if (i == 0)
                return TeleportAt(0f, 50f);
            if (i == 10)
                return TeleportAt(80f, 51f); // large lateral TELEPORT
            return Input(100f, 0f);
        });
        var a = Assert.Single(ReplayValidator.Analyze(data));
        Assert.Equal(ReplayAnomalyKind.TeleportLateral, a.Kind);
        Assert.Equal(10, a.Frame);
    }

    [Fact]
    public void RestartDropToSpawn_IsNotFlagged()
    {
        var data = Track(20, i =>
        {
            if (i == 0)
                return TeleportAt(20f, 100f);
            if (i == 10)
                return TeleportAt(-44.28f, -2.42f); // spawn restart
            return Input();
        });
        Assert.Empty(ReplayValidator.Analyze(data));
    }

    [Fact]
    public void SameDropOutsideSpawn_IsFlagged()
    {
        var data = Track(20, i =>
        {
            if (i == 0)
                return TeleportAt(20f, 100f);
            if (i == 10)
                return TeleportAt(120f, -2.42f);
            return Input();
        });
        var a = Assert.Single(ReplayValidator.Analyze(data));
        Assert.Equal(ReplayAnomalyKind.TeleportLateral, a.Kind);
        Assert.Equal(10, a.Frame);
    }

    [Fact]
    public void TeleportUp_IsFlagged()
    {
        var data = Track(20, i =>
        {
            if (i == 0)
                return TeleportAt(5f, 20f);
            if (i == 5)
                return TeleportAt(6f, 400f); // +380 cheat teleport
            return Input(200f, 10f);
        });
        var a = Assert.Single(ReplayValidator.Analyze(data));
        Assert.Equal(ReplayAnomalyKind.TeleportUp, a.Kind);
        Assert.Equal(5, a.Frame);
    }

    [Fact]
    public void SaveRestoreSizedSnap_IsNotFlagged()
    {
        // ~195 u rise under TELEPORT_UP threshold (250).
        var data = Track(20, i =>
        {
            if (i == 0)
                return TeleportAt(5f, 20f);
            if (i == 5)
                return TeleportAt(6f, 215f);
            return Input();
        });
        Assert.Empty(ReplayValidator.Analyze(data));
    }

    [Fact]
    public void MotorClamp_IsFlagged()
    {
        var data = Track(10, i =>
        {
            if (i == 0)
                return TeleportAt(-44f, -2f);
            if (i == 3)
                return Input(900f, 0f); // over ±800
            return Input(100f, 5f);
        });
        var a = Assert.Single(ReplayValidator.Analyze(data));
        Assert.Equal(ReplayAnomalyKind.MotorClamp, a.Kind);
    }

    [Fact]
    public void MissingTeleport_IsFlagged()
    {
        var data = Track(30, i => Input(100f, 0f));
        var a = Assert.Single(ReplayValidator.Analyze(data));
        Assert.Equal(ReplayAnomalyKind.MissingTeleport, a.Kind);
    }

    [Fact]
    public void CleanMotorTape_HasZeroAnomalies()
    {
        var data = ReplayFormatTests.MakeReplay(120, 90_000);
        // MakeReplay has teleports at spawn and mid; motors within clamps.
        Assert.Empty(ReplayValidator.Analyze(data));
    }

}
