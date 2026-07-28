using NMSL.Shared.Replay;

namespace NMSL.Server.Core;

public enum ReplayAnomalyKind
{
    TeleportUp,
    TeleportLateral,
    SustainedAscent,
    FrozenClimb,
    /// <summary>Tape has no TELEPORT keyframe (cannot establish start pose / bot altitude).</summary>
    MissingTeleport,
    /// <summary>INPUT motor speeds exceed the game's hard clamps (±800 hinge / ±50 slider).</summary>
    MotorClamp,
}

/// <summary>One suspicious event found in a replay tape.</summary>
public sealed class ReplayAnomaly
{
    public ReplayAnomaly(ReplayAnomalyKind kind, int frame, float timeSec, string detail)
    {
        Kind = kind;
        Frame = frame;
        TimeSec = timeSec;
        Detail = detail;
    }

    public ReplayAnomalyKind Kind { get; }

    /// <summary>Frame index where the anomaly starts.</summary>
    public int Frame { get; }

    /// <summary>Replay time of <see cref="Frame"/> in seconds.</summary>
    public float TimeSec { get; }

    public string Detail { get; }

    public string Code => Kind switch
    {
        ReplayAnomalyKind.TeleportUp => "TELEPORT_UP",
        ReplayAnomalyKind.TeleportLateral => "TELEPORT_LATERAL",
        ReplayAnomalyKind.SustainedAscent => "SUSTAINED_ASCENT",
        ReplayAnomalyKind.FrozenClimb => "FROZEN_CLIMB",
        ReplayAnomalyKind.MissingTeleport => "MISSING_TELEPORT",
        ReplayAnomalyKind.MotorClamp => "MOTOR_CLAMP",
        _ => "UNKNOWN",
    };

    public override string ToString() => $"{Code}@f{Frame}/{TimeSec:F1}s({Detail})";
}

/// <summary>
/// Plausibility anticheat for NMSLRPL2 motor+teleport tapes.
///
/// Climb is motor-driven (INPUT at 120 Hz); pot/tip world coords are NOT the drive
/// signal. TELEPORT frames are full-body snapshots emitted on soft-reset / match pin /
/// mod teleport (and discontinuity capture). Heuristics:
/// <list type="bullet">
/// <item>TELEPORT_UP / TELEPORT_LATERAL: consecutive TELEPORT pot jumps past thresholds
/// (same calibration spirit as the old tip track — spawn restarts exempt).</item>
/// <item>MOTOR_CLAMP: recorded hinge/slider beyond vanilla ±800 / ±50 (unclamped record
/// vs clamped live can desync; also a cheat signal if inflated).</item>
/// <item>MISSING_TELEPORT: empty tape of pure INPUT with no pose keyframe.</item>
/// <item>SUSTAINED_ASCENT / FROZEN_CLIMB: retained for API compat; motor tapes rarely
/// trip them (need pot track between teleports — only TELEPORT samples contribute).</item>
/// </list>
/// </summary>
public static class ReplayValidator
{
    /// <summary>One TELEPORT pot rise above this is TELEPORT_UP (legit save-restore snaps measured up to ~197; modpack cheat ~352).</summary>
    public const float TeleportUpUnits = 250f;

    /// <summary>One TELEPORT |dx| above this (without spawn restart) is TELEPORT_LATERAL.</summary>
    public const float LateralUnits = 50f;

    /// <summary>Vanilla PlayerControl hinge motor clamp.</summary>
    public const float HingeMotorMax = 800f;

    /// <summary>Vanilla PlayerControl slider motor clamp.</summary>
    public const float SliderMotorMax = 50f;

    /// <summary>Allow tiny float noise past the clamp before flagging.</summary>
    public const float MotorClampEpsilon = 1f;

    /// <summary>SUSTAINED_ASCENT when average upward TELEPORT-sampled velocity over a window exceeds this.</summary>
    public const float SustainedAscentUnitsPerSec = 35f;

    public const float SustainedWindowSec = 2f;

    // Spawn plateau is (-44.28, -2.42); a drop landing here is a legit in-game restart.
    public const float SpawnXMin = -55f;
    public const float SpawnXMax = -30f;
    public const float SpawnYMax = 5f;

    public const int MaxAnomalies = 256;

    public static List<ReplayAnomaly> Analyze(ReplayData replay)
    {
        var anomalies = new List<ReplayAnomaly>();
        var frames = replay.Frames;
        if (frames == null || frames.Count == 0)
            return anomalies;

        float hz = replay.Header.TickHz;
        if (hz is < 5f or > 240f)
            hz = ReplayData.DefaultTickHz;

        bool anyTeleport = false;
        int lastTeleportIdx = -1;
        float lastPotX = 0f, lastPotY = 0f;

        // Sliding window over TELEPORT samples only for sustained ascent.
        var tpIdx = new List<int>(64);
        var tpY = new List<float>(64);

        for (int i = 0; i < frames.Count && anomalies.Count < MaxAnomalies; i++)
        {
            ReplayFrame f = frames[i];
            float t = i / hz;

            // Motor clamp on every INPUT (and TELEPORT motors if set).
            if (MathF.Abs(f.HingeMotorSpeed) > HingeMotorMax + MotorClampEpsilon
                || MathF.Abs(f.SliderMotorSpeed) > SliderMotorMax + MotorClampEpsilon)
            {
                anomalies.Add(new ReplayAnomaly(ReplayAnomalyKind.MotorClamp, i, t,
                    $"hinge={f.HingeMotorSpeed:F1} slider={f.SliderMotorSpeed:F1} (limits ±{HingeMotorMax:0}/±{SliderMotorMax:0})"));
            }

            if (f.Cmd != ReplayCmdType.Teleport)
                continue;

            anyTeleport = true;
            float potX = f.PotX;
            float potY = f.PotY;

            if (lastTeleportIdx >= 0)
            {
                float dy = potY - lastPotY;
                float dx = potX - lastPotX;
                bool spawnRestart = dy < 0
                    && potX >= SpawnXMin && potX <= SpawnXMax && potY < SpawnYMax;

                if (!spawnRestart)
                {
                    if (dy > TeleportUpUnits)
                    {
                        anomalies.Add(new ReplayAnomaly(ReplayAnomalyKind.TeleportUp, i, t,
                            $"TELEPORT rose {dy:F1}u, y {lastPotY:F1}->{potY:F1}"));
                    }
                    if (MathF.Abs(dx) > LateralUnits && dy <= TeleportUpUnits)
                    {
                        // Large lateral without a huge vertical cheat snap.
                        anomalies.Add(new ReplayAnomaly(ReplayAnomalyKind.TeleportLateral, i, t,
                            $"TELEPORT moved {dx:F1}u sideways, x {lastPotX:F1}->{potX:F1}"));
                    }
                    else if (MathF.Abs(dx) > LateralUnits * 2f)
                    {
                        anomalies.Add(new ReplayAnomaly(ReplayAnomalyKind.TeleportLateral, i, t,
                            $"TELEPORT moved {dx:F1}u sideways, x {lastPotX:F1}->{potX:F1}"));
                    }
                }
            }

            lastTeleportIdx = i;
            lastPotX = potX;
            lastPotY = potY;
            tpIdx.Add(i);
            tpY.Add(potY);
        }

        if (!anyTeleport && frames.Count > 0)
        {
            anomalies.Add(new ReplayAnomaly(ReplayAnomalyKind.MissingTeleport, 0, 0f,
                "tape has no TELEPORT keyframe (cannot establish start pose)"));
        }

        // Sustained ascent over TELEPORT sample times (sparse).
        if (tpIdx.Count >= 2 && anomalies.Count < MaxAnomalies)
        {
            int windowFrames = Math.Max(1, (int)MathF.Round(SustainedWindowSec * hz));
            for (int a = 0; a < tpIdx.Count; a++)
            {
                int i0 = tpIdx[a];
                float y0 = tpY[a];
                for (int b = a + 1; b < tpIdx.Count; b++)
                {
                    int i1 = tpIdx[b];
                    if (i1 - i0 < windowFrames)
                        continue;
                    float dt = (i1 - i0) / hz;
                    if (dt < SustainedWindowSec * 0.9f)
                        continue;
                    float ascent = (tpY[b] - y0) / dt;
                    if (ascent > SustainedAscentUnitsPerSec)
                    {
                        anomalies.Add(new ReplayAnomaly(ReplayAnomalyKind.SustainedAscent, i0, i0 / hz,
                            $"avg ascent {ascent:F1}u/s over {dt:F1}s TELEPORT span (limit {SustainedAscentUnitsPerSec:F0})"));
                    }
                    break; // only first window from each start
                }
                if (anomalies.Count >= MaxAnomalies)
                    break;
            }
        }

        return anomalies;
    }

    /// <summary>Compact single-line summary for logs and the replays.flag_reason column.</summary>
    public static string Describe(IReadOnlyList<ReplayAnomaly> anomalies)
    {
        string text = string.Join("; ", anomalies);
        return text.Length <= 500 ? text : text[..500] + "…";
    }
}
