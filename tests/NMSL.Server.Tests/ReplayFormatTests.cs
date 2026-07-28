using System.IO.Compression;
using System.Text;
using NMSL.Shared;
using NMSL.Shared.Replay;
using Xunit;

namespace NMSL.Server.Tests;

public class ReplayFormatTests
{
    /// <summary>Synthetic NMSLRPL2 tape: start TELEPORT + INPUT motor ticks.</summary>
    internal static ReplayData MakeReplay(int frames = 100, long timeMs = 90_000)
    {
        var data = new ReplayData
        {
            Header =
            {
                Version = ReplayData.CurrentVersion,
                Mode = GameMode.Speedrun,
                Player = "runner",
                StartedUnixMs = 1_700_000_000_000,
                TickHz = ReplayData.DefaultTickHz,
                GameVersion = "1.6",
                MapId = "default",
                DurationMs = timeMs,
                TimeMs = timeMs,
            },
        };
        // Frame 0: match-start TELEPORT at spawn. Remaining ticks are INPUT motors
        // within vanilla clamps (no mid-tape TELEPORT — those are soft-reset only),
        // each with a climbing display track for BotPlayer / spectate trails.
        data.Frames.Add(MakeTeleport(-44.28f, -2.42f, 0f, -43.3f, -2.0f));
        for (int i = 1; i < frames; i++)
        {
            float y = -2.42f + 0.05f * i;
            var input = ReplayFrame.MakeInput(
                hingeMotor: (i % 2 == 0) ? -400f : 400f,
                sliderMotor: (i % 5 == 0) ? 20f : 0f);
            input.HingePos = (i * 7) % 360 - 180f;
            input.SliderPos = -0.77f + 0.01f * i;
            input.PotX = -44.28f;
            input.PotY = y;
            input.PotRotDeg = (i * 3) % 360;
            input.HammerX = -43.3f;
            input.HammerY = y + 3f;
            data.Frames.Add(input);
        }
        return data;
    }

    internal static ReplayFrame MakeTeleport(float potX, float potY, float potRot,
        float hammerX, float hammerY)
    {
        var f = new ReplayFrame
        {
            Cmd = ReplayCmdType.Teleport,
            HingeMotorSpeed = 0f,
            SliderMotorSpeed = 0f,
            PlayerPosX = potX,
            PlayerPosY = potY,
            PlayerPosZ = 0f,
            PlayerRotX = 0f,
            PlayerRotY = 0f,
            PlayerRotZ = 0f,
            PlayerRotW = 1f,
            HingePos = -1109f,
            HingeVel = 0f,
            SliderPos = -0.77f,
            SliderVel = 0f,
        };
        f.SetRb(0, new RbSnapshot { PosX = potX, PosY = potY, Angle = potRot });
        f.SetRb(5, new RbSnapshot { PosX = hammerX, PosY = hammerY, Angle = potRot });
        // Intermediate RBs roughly along the shaft.
        for (int i = 1; i < 5; i++)
        {
            float t = i / 5f;
            f.SetRb(i, new RbSnapshot
            {
                PosX = potX + (hammerX - potX) * t,
                PosY = potY + (hammerY - potY) * t,
                Angle = potRot,
            });
        }
        return f;
    }

    [Fact]
    public void Roundtrip_PreservesHeaderAndFrames()
    {
        var original = MakeReplay(250, 123_456);
        byte[] gz = original.ToGzipBytes();
        var loaded = ReplayData.FromGzipBytes(gz);

        Assert.Equal(ReplayData.CurrentVersion, loaded.Header.Version);
        Assert.Equal(GameMode.Speedrun, loaded.Header.Mode);
        Assert.Equal("runner", loaded.Header.Player);
        Assert.Equal(1_700_000_000_000, loaded.Header.StartedUnixMs);
        Assert.Equal(ReplayData.DefaultTickHz, loaded.Header.TickHz);
        Assert.Equal("1.6", loaded.Header.GameVersion);
        Assert.Equal("default", loaded.Header.MapId);
        Assert.Equal(123_456, loaded.Header.DurationMs);
        Assert.Equal(123_456, loaded.Header.TimeMs);
        Assert.Equal(original.Frames.Count, loaded.Frames.Count);
        Assert.Equal(ReplayCmdType.Teleport, loaded.Frames[0].Cmd);
        for (int i = 0; i < original.Frames.Count; i++)
        {
            Assert.Equal(original.Frames[i].Cmd, loaded.Frames[i].Cmd);
            Assert.Equal(original.Frames[i].HingeMotorSpeed, loaded.Frames[i].HingeMotorSpeed);
            Assert.Equal(original.Frames[i].SliderMotorSpeed, loaded.Frames[i].SliderMotorSpeed);
            Assert.Equal(original.Frames[i].HingePos, loaded.Frames[i].HingePos);
            Assert.Equal(original.Frames[i].SliderPos, loaded.Frames[i].SliderPos);
            // TELEPORT snapshot + INPUT display track both round-trip pot/tip.
            Assert.Equal(original.Frames[i].PotX, loaded.Frames[i].PotX);
            Assert.Equal(original.Frames[i].PotY, loaded.Frames[i].PotY);
            Assert.Equal(original.Frames[i].HammerX, loaded.Frames[i].HammerX);
            Assert.Equal(original.Frames[i].HammerY, loaded.Frames[i].HammerY);
        }
    }

    [Fact]
    public void Roundtrip_ThroughFile()
    {
        using var dir = new TempDir();
        string path = Path.Combine(dir.Path, "run.nmslrpl");
        var original = MakeReplay(10);
        original.SaveFile(path);
        var loaded = ReplayData.LoadFile(path);
        Assert.Equal(10, loaded.Frames.Count);
        Assert.Equal("runner", loaded.Header.Player);
        Assert.Equal(ReplayCmdType.Teleport, loaded.Frames[0].Cmd);
    }

    [Fact]
    public void NonReplayBytes_Throw()
    {
        Assert.ThrowsAny<Exception>(() => ReplayData.FromGzipBytes(new byte[] { 1, 2, 3, 4, 5 }));
    }

    [Fact]
    public void LegacyRpl1_IsRejected()
    {
        // Minimal gzipped NMSLRPL1 header so FromGzipBytes sees the old magic.
        byte[] rpl1 = MakeLegacyRpl1Gzip();
        var ex = Assert.Throws<InvalidDataException>(() => ReplayData.FromGzipBytes(rpl1));
        Assert.Contains("NMSLRPL1", ex.Message);

        Assert.Equal("legacy_rpl1", NMSL.Server.Core.ReplayStore.Validate(rpl1));
    }

    [Fact]
    public void Version2_InputLayout_StillLoads()
    {
        // Hand-build a v2 gzip (INPUT without joint fields) so old local files keep working.
        byte[] v2 = MakeLegacyRpl2v2Gzip();
        var loaded = ReplayData.FromGzipBytes(v2);
        Assert.Equal(2, loaded.Header.Version);
        Assert.Equal(2, loaded.Frames.Count);
        Assert.Equal(ReplayCmdType.Teleport, loaded.Frames[0].Cmd);
        Assert.Equal(ReplayCmdType.Input, loaded.Frames[1].Cmd);
        Assert.Equal(10f, loaded.Frames[1].PotY);
        Assert.Equal(0f, loaded.Frames[1].HingePos); // not present on v2 wire
        Assert.Null(NMSL.Server.Core.ReplayStore.Validate(v2));
    }

    [Fact]
    public void ReplayStore_ValidatesUploads()
    {
        Assert.Equal("empty", NMSL.Server.Core.ReplayStore.Validate(null));
        Assert.Equal("empty", NMSL.Server.Core.ReplayStore.Validate(Array.Empty<byte>()));
        Assert.Equal("unparseable", NMSL.Server.Core.ReplayStore.Validate(new byte[] { 9, 9, 9 }));
        Assert.Null(NMSL.Server.Core.ReplayStore.Validate(MakeReplay(5).ToGzipBytes()));
    }

    [Fact]
    public void ForwardFill_CarriesTeleportPoseAcrossInputWithoutDisplay()
    {
        // In-memory INPUT with no display → save writes zeros → load forward-fills.
        var data = new ReplayData
        {
            Header = { Version = ReplayData.CurrentVersion, TickHz = 120f, TimeMs = 1000, DurationMs = 1000 },
        };
        data.Frames.Add(MakeTeleport(1f, 2f, 10f, 3f, 4f));
        data.Frames.Add(ReplayFrame.MakeInput(100f, 5f));
        data.Frames.Add(ReplayFrame.MakeInput(-100f, 0f));
        byte[] gz = data.ToGzipBytes();
        var loaded = ReplayData.FromGzipBytes(gz);
        Assert.Equal(1f, loaded.Frames[1].PotX);
        Assert.Equal(2f, loaded.Frames[1].PotY);
        Assert.Equal(3f, loaded.Frames[2].HammerX);
        Assert.Equal(4f, loaded.Frames[2].HammerY);
        // Joint state forward-filled from TELEPORT.
        Assert.Equal(-1109f, loaded.Frames[1].HingePos);
        Assert.Equal(-0.77f, loaded.Frames[1].SliderPos);
    }

    [Fact]
    public void InputDisplayTrack_RoundTripsWithoutForwardFillOverwrite()
    {
        var data = new ReplayData
        {
            Header = { Version = ReplayData.CurrentVersion, TickHz = 120f, TimeMs = 1000, DurationMs = 1000 },
        };
        data.Frames.Add(MakeTeleport(1f, 2f, 10f, 3f, 4f));
        var climb = ReplayFrame.MakeInput(100f, 5f);
        climb.HingePos = 12.5f;
        climb.SliderPos = -0.5f;
        climb.PotX = 5f;
        climb.PotY = 50f;
        climb.PotRotDeg = 30f;
        climb.HammerX = 6f;
        climb.HammerY = 53f;
        data.Frames.Add(climb);
        byte[] gz = data.ToGzipBytes();
        var loaded = ReplayData.FromGzipBytes(gz);
        Assert.Equal(5f, loaded.Frames[1].PotX);
        Assert.Equal(50f, loaded.Frames[1].PotY);
        Assert.Equal(30f, loaded.Frames[1].PotRotDeg);
        Assert.Equal(6f, loaded.Frames[1].HammerX);
        Assert.Equal(53f, loaded.Frames[1].HammerY);
        Assert.Equal(12.5f, loaded.Frames[1].HingePos);
        Assert.Equal(-0.5f, loaded.Frames[1].SliderPos);
    }

    private static byte[] MakeLegacyRpl1Gzip()
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionMode.Compress, leaveOpen: true))
        using (var w = new BinaryWriter(gz, Encoding.UTF8))
        {
            w.Write(Encoding.ASCII.GetBytes("NMSLRPL1"));
            w.Write((byte)1);
            w.Write((byte)GameMode.Speedrun);
            w.Write("legacy");
            w.Write(0L);
            w.Write(30f);
            w.Write("1.6");
            w.Write("default");
            w.Write(1000L);
            w.Write(1000L);
            w.Write(1); // one frame
            w.Write(0f); w.Write(0f); w.Write(0f); w.Write(1f); w.Write(1f);
        }
        return ms.ToArray();
    }

    /// <summary>Minimal v2 tape: TELEPORT + one INPUT without joint fields on the wire.</summary>
    private static byte[] MakeLegacyRpl2v2Gzip()
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionMode.Compress, leaveOpen: true))
        using (var w = new BinaryWriter(gz, Encoding.UTF8))
        {
            w.Write(Encoding.ASCII.GetBytes("NMSLRPL2"));
            w.Write((byte)2); // version 2
            w.Write((byte)GameMode.Speedrun);
            w.Write("old");
            w.Write(0L);
            w.Write(120f);
            w.Write("1.6");
            w.Write("default");
            w.Write(1000L);
            w.Write(1000L);
            w.Write(2); // frames

            // TELEPORT
            w.Write((byte)ReplayCmdType.Teleport);
            w.Write(0f); w.Write(0f); // motors
            w.Write(0f); w.Write(0f); w.Write(0f); // player pos
            w.Write(0f); w.Write(0f); w.Write(0f); w.Write(1f); // quat
            for (int i = 0; i < 6; i++)
            {
                w.Write(0f); w.Write((float)i * 0.1f); // pos
                w.Write(0f); w.Write(0f); // vel
                w.Write(0f); // angVel
                w.Write(0f); // angle
            }
            w.Write(-1109f); w.Write(0f); // hinge
            w.Write(-0.77f); w.Write(0f); // slider

            // INPUT (v2: no joint fields)
            w.Write((byte)ReplayCmdType.Input);
            w.Write(100f); w.Write(5f); // motors
            w.Write(0f); w.Write(10f); w.Write(0f); // pot
            w.Write(1f); w.Write(11f); // hammer
        }
        return ms.ToArray();
    }
}
