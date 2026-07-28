using System.Text;
using NMSL.Shared;
using NMSL.Shared.Replay;

namespace NMSL.Server.Core;

/// <summary>
/// Admin-side helpers for testing the NMSLRPL2 motor/teleport pipeline without a full
/// competitive run: synthetic tapes, parse/validate reports, and a reserved owner account
/// for imported temp recordings.
/// </summary>
public static class ReplayLab
{
    public const string OwnerUsername = "TEST LAB";
    public const string ContextPrefix = "test-lab:";

    /// <summary>Build a tiny valid RPL2 tape (TELEPORT keyframe + INPUT motors + display track).</summary>
    public static ReplayData BuildSynthetic(int inputFrames = 240, string player = "TEST")
    {
        if (inputFrames < 1)
            inputFrames = 1;
        if (inputFrames > 120 * 60) // 1 min @ 120 Hz
            inputFrames = 120 * 60;

        var data = new ReplayData();
        data.Header.Version = ReplayData.CurrentVersion;
        data.Header.Mode = GameMode.FreeRoam;
        data.Header.Player = player ?? "TEST";
        data.Header.StartedUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        data.Header.TickHz = ReplayData.DefaultTickHz;
        data.Header.GameVersion = "1.6-lab";
        data.Header.MapId = "default";
        data.Header.DurationMs = (long)((1 + inputFrames) * (1000.0 / ReplayData.DefaultTickHz));
        data.Header.TimeMs = data.Header.DurationMs;

        // Frame 0: match-start TELEPORT snapshot at pot origin.
        var tp = new ReplayFrame
        {
            Cmd = ReplayCmdType.Teleport,
            HingeMotorSpeed = 0f,
            SliderMotorSpeed = 0f,
            PlayerPosX = 0f,
            PlayerPosY = 0f,
            PlayerPosZ = 0f,
            PlayerRotX = 0f,
            PlayerRotY = 0f,
            PlayerRotZ = 0f,
            PlayerRotW = 1f,
        };
        for (int i = 0; i < ReplayFrame.RbCount; i++)
        {
            float y = i * 0.1f;
            tp.SetRb(i, new RbSnapshot
            {
                PosX = 0f,
                PosY = y,
                VelX = 0f,
                VelY = 0f,
                AngVel = 0f,
                Angle = 0f,
            });
        }
        tp.HingePos = 0f;
        tp.HingeVel = 0f;
        tp.SliderPos = 0f;
        tp.SliderVel = 0f;
        data.Frames.Add(tp);

        // INPUT ticks: gentle motors + climbing display track (BotPlayer / trails).
        for (int i = 0; i < inputFrames; i++)
        {
            float t = i / (float)Math.Max(1, inputFrames - 1);
            float potY = t * 50f; // mild climb for HUD altitude
            float hinge = (float)Math.Sin(i * 0.15) * 200f;
            float slider = (float)Math.Cos(i * 0.1) * 20f;
            var f = ReplayFrame.MakeInput(hinge, slider);
            // v3 joint track (drive) + display pot/tip.
            f.HingePos = hinge * 0.05f;
            f.SliderPos = -0.5f + t * 1.0f;
            f.PotX = 0f;
            f.PotY = potY;
            f.PotRotDeg = hinge * 0.01f;
            f.HammerX = 0.5f + (float)Math.Sin(i * 0.15) * 0.2f;
            f.HammerY = potY + 1.2f;
            data.Frames.Add(f);
        }

        // Soft-reset style TELEPORT mid-tape so seek/teleport paths are testable.
        if (inputFrames >= 60)
        {
            int mid = 1 + inputFrames / 2;
            var midTp = tp;
            midTp.Cmd = ReplayCmdType.Teleport;
            midTp.PlayerPosY = 5f;
            for (int i = 0; i < ReplayFrame.RbCount; i++)
            {
                var rb = midTp.GetRb(i);
                rb.PosY = 5f + i * 0.1f;
                midTp.SetRb(i, rb);
            }
            data.Frames[mid] = midTp;
        }

        return data;
    }

    /// <summary>Human-readable inspection of an RPL2 tape (format + anticheat).</summary>
    public static string Analyze(ReplayData data, string? sourceLabel = null)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrEmpty(sourceLabel))
            sb.AppendLine("Source: " + sourceLabel);
        if (data == null)
        {
            sb.AppendLine("ERROR: null replay");
            return sb.ToString();
        }

        var h = data.Header;
        sb.AppendLine($"Format: NMSLRPL{h.Version}  TickHz={h.TickHz:0.#}  Mode={h.Mode}");
        sb.AppendLine($"Player: {h.Player}  Map={h.MapId}  Game={h.GameVersion}");
        sb.AppendLine($"TimeMs={h.TimeMs}  DurationMs={h.DurationMs}  StartedUnixMs={h.StartedUnixMs}");
        sb.AppendLine($"Frames: {data.Frames.Count}");

        int inputs = 0, teleports = 0;
        float maxHj = 0, maxSj = 0;
        float minPotY = float.MaxValue, maxPotY = float.MinValue;
        int firstTp = -1, lastTp = -1;
        for (int i = 0; i < data.Frames.Count; i++)
        {
            var f = data.Frames[i];
            if (f.Cmd == ReplayCmdType.Teleport)
            {
                teleports++;
                if (firstTp < 0) firstTp = i;
                lastTp = i;
            }
            else
            {
                inputs++;
                maxHj = Math.Max(maxHj, Math.Abs(f.HingeMotorSpeed));
                maxSj = Math.Max(maxSj, Math.Abs(f.SliderMotorSpeed));
            }
            float py = f.PotY;
            if (py < minPotY) minPotY = py;
            if (py > maxPotY) maxPotY = py;
        }
        if (data.Frames.Count == 0)
        {
            minPotY = 0;
            maxPotY = 0;
        }

        sb.AppendLine($"  INPUT={inputs}  TELEPORT={teleports}");
        sb.AppendLine($"  First TELEPORT idx={firstTp}  Last TELEPORT idx={lastTp}");
        sb.AppendLine($"  Max |hinge motor|={maxHj:0.#}  Max |slider motor|={maxSj:0.#}");
        sb.AppendLine($"  PotY range (display)={minPotY:0.###} .. {maxPotY:0.###}");

        int seekProbe = data.Frames.Count > 0 ? data.Frames.Count / 2 : 0;
        int prior = data.FindPriorTeleport(seekProbe);
        sb.AppendLine($"  FindPriorTeleport({seekProbe}) = {prior}");

        // Gzip size estimate
        try
        {
            byte[] gz = data.ToGzipBytes();
            sb.AppendLine($"  Gzip size: {gz.Length:N0} bytes");
            string? vErr = ReplayStore.Validate(gz, out _);
            sb.AppendLine(vErr == null
                ? "  Store.Validate: OK"
                : "  Store.Validate: FAIL " + vErr);
        }
        catch (Exception ex)
        {
            sb.AppendLine("  Gzip/Validate exception: " + ex.Message);
        }

        var anomalies = ReplayValidator.Analyze(data);
        if (anomalies.Count == 0)
            sb.AppendLine("  Anticheat: clean");
        else
        {
            sb.AppendLine("  Anticheat: " + anomalies.Count + " anomaly(ies)");
            sb.AppendLine("  " + ReplayValidator.Describe(anomalies));
        }

        return sb.ToString();
    }

    /// <summary>
    /// Round-trip self-test: synthetic → gzip → parse → seek keyframe. Returns (ok, report).
    /// </summary>
    public static (bool Ok, string Report) SelfTest()
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== ReplayLab Self-Test (NMSLRPL2) ===");
        try
        {
            var built = BuildSynthetic(120);
            sb.AppendLine(Analyze(built, "synthetic in-memory"));

            byte[] gz = built.ToGzipBytes();
            string? err = ReplayStore.Validate(gz, out var parsed);
            if (err != null || parsed == null)
            {
                sb.AppendLine("FAIL: Validate after gzip: " + (err ?? "null parse"));
                return (false, sb.ToString());
            }

            if (parsed.Frames.Count != built.Frames.Count)
            {
                sb.AppendLine($"FAIL: frame count {parsed.Frames.Count} != {built.Frames.Count}");
                return (false, sb.ToString());
            }

            if (parsed.Frames[0].Cmd != ReplayCmdType.Teleport)
            {
                sb.AppendLine("FAIL: frame 0 is not TELEPORT");
                return (false, sb.ToString());
            }

            int mid = parsed.Frames.Count / 2;
            int key = parsed.FindPriorTeleport(mid);
            if (key < 0)
            {
                sb.AppendLine("FAIL: no prior TELEPORT for mid frame");
                return (false, sb.ToString());
            }

            // Spot-check motors survived
            for (int i = 1; i < Math.Min(10, parsed.Frames.Count); i++)
            {
                if (parsed.Frames[i].Cmd != ReplayCmdType.Input)
                    continue;
                if (Math.Abs(parsed.Frames[i].HingeMotorSpeed - built.Frames[i].HingeMotorSpeed) > 1e-3f)
                {
                    sb.AppendLine($"FAIL: hinge motor mismatch at frame {i}");
                    return (false, sb.ToString());
                }
            }

            sb.AppendLine("PASS: round-trip + seek keyframe OK");
            return (true, sb.ToString());
        }
        catch (Exception ex)
        {
            sb.AppendLine("FAIL: exception " + ex);
            return (false, sb.ToString());
        }
    }
}
