using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace NMSL.Shared.Replay
{
    public class ReplayHeader
    {
        public byte Version = ReplayData.CurrentVersion;
        public GameMode Mode = GameMode.Speedrun;
        public string Player = "";
        public long StartedUnixMs;
        /// <summary>Physics sample rate. TAS-port tapes are 120 Hz FixedUpdate.</summary>
        public float TickHz = ReplayData.DefaultTickHz;
        public string GameVersion = "1.6";
        public string MapId = "default";
        public long DurationMs;
        /// <summary>Finish time; -1 for unfinished runs.</summary>
        public long TimeMs = -1;
    }

    /// <summary>Per FixedUpdate command: motor+joint INPUT or full-body TELEPORT.</summary>
    public enum ReplayCmdType : byte
    {
        Input = 0,
        Teleport = 1,
    }

    /// <summary>One Rigidbody2D slice inside a TELEPORT snapshot (stable GetComponentsInChildren order).</summary>
    public struct RbSnapshot
    {
        public float PosX, PosY;
        public float VelX, VelY;
        public float AngVel;
        public float Angle;
    }

    /// <summary>
    /// One FixedUpdate tick of an NMSLRPL2 tape (version 3+).
    /// <list type="bullet">
    /// <item><see cref="ReplayCmdType.Input"/>: motors + <b>joint state</b>
    /// (<see cref="HingePos"/> = hj.jointAngle, <see cref="SliderPos"/> = sj.jointTranslation)
    /// drive kinematic playback; pot/tip display track for trails/BotPlayer.</item>
    /// <item><see cref="ReplayCmdType.Teleport"/>: full player + 6-RB + joint snapshot.</item>
    /// </list>
    /// View playback applies joint state (not tip-distance IK). Tip COM is a result of
    /// the joint chain; HammerX/Y remain the recorded tip mass for validation/trails.
    /// </summary>
    public struct ReplayFrame
    {
        public const int RbCount = 6;

        public ReplayCmdType Cmd;
        public float HingeMotorSpeed;
        public float SliderMotorSpeed;

        public float PlayerPosX, PlayerPosY, PlayerPosZ;
        public float PlayerRotX, PlayerRotY, PlayerRotZ, PlayerRotW;

        public RbSnapshot Rb0, Rb1, Rb2, Rb3, Rb4, Rb5;

        /// <summary>HingeJoint2D.jointAngle (degrees) after this FixedUpdate.</summary>
        public float HingePos;
        public float HingeVel;
        /// <summary>SliderJoint2D.jointTranslation after this FixedUpdate.</summary>
        public float SliderPos;
        public float SliderVel;

        /// <summary>Pot rigidbody position X (RB0). Display track on INPUT; snapshot on TELEPORT.</summary>
        public float PotX
        {
            get { return Rb0.PosX; }
            set
            {
                var rb = Rb0;
                rb.PosX = value;
                Rb0 = rb;
            }
        }

        /// <summary>Pot rigidbody position Y (RB0).</summary>
        public float PotY
        {
            get { return Rb0.PosY; }
            set
            {
                var rb = Rb0;
                rb.PosY = value;
                Rb0 = rb;
            }
        }

        /// <summary>Pot rigidbody rotation degrees (RB0.Angle).</summary>
        public float PotRotDeg
        {
            get { return Rb0.Angle; }
            set
            {
                var rb = Rb0;
                rb.Angle = value;
                Rb0 = rb;
            }
        }

        /// <summary>Hammer tip mass/COM position X (RB5 on TELEPORT; display on INPUT).</summary>
        public float HammerX
        {
            get { return Rb5.PosX; }
            set
            {
                var rb = Rb5;
                rb.PosX = value;
                Rb5 = rb;
            }
        }

        /// <summary>Hammer tip mass/COM position Y (RB5 on TELEPORT; display on INPUT).</summary>
        public float HammerY
        {
            get { return Rb5.PosY; }
            set
            {
                var rb = Rb5;
                rb.PosY = value;
                Rb5 = rb;
            }
        }

        public RbSnapshot GetRb(int index)
        {
            switch (index)
            {
                case 0: return Rb0;
                case 1: return Rb1;
                case 2: return Rb2;
                case 3: return Rb3;
                case 4: return Rb4;
                case 5: return Rb5;
                default: throw new ArgumentOutOfRangeException(nameof(index));
            }
        }

        public void SetRb(int index, RbSnapshot snap)
        {
            switch (index)
            {
                case 0: Rb0 = snap; break;
                case 1: Rb1 = snap; break;
                case 2: Rb2 = snap; break;
                case 3: Rb3 = snap; break;
                case 4: Rb4 = snap; break;
                case 5: Rb5 = snap; break;
                default: throw new ArgumentOutOfRangeException(nameof(index));
            }
        }

        public static ReplayFrame MakeInput(float hingeMotor, float sliderMotor)
        {
            return new ReplayFrame
            {
                Cmd = ReplayCmdType.Input,
                HingeMotorSpeed = hingeMotor,
                SliderMotorSpeed = sliderMotor,
            };
        }
    }

    /// <summary>
    /// Interpolable ghost pose: pot + tip mass + hinge/slider joint state.
    /// </summary>
    public struct LivePose
    {
        public float PotX, PotY, PotRotDeg, HammerX, HammerY;
        /// <summary>HingeJoint2D.jointAngle (drive).</summary>
        public float HingePos;
        /// <summary>SliderJoint2D.jointTranslation (drive).</summary>
        public float SliderPos;
        /// <summary>When false, hinge/slider fields are unset (legacy tip-only).</summary>
        public bool HasJoints;
    }

    /// <summary>
    /// Binary replay: magic "NMSLRPL2", header version 3, FixedUpdate commands.
    /// v3 INPUT includes jointAngle + jointTranslation. NMSLRPL1 and v2 rejected.
    /// </summary>
    public class ReplayData
    {
        /// <summary>v3 = motors + joint state on every INPUT frame.</summary>
        public const byte CurrentVersion = 3;
        public const float DefaultTickHz = 120f;
        public const int RbCount = ReplayFrame.RbCount;

        private static readonly byte[] MagicV2 = Encoding.ASCII.GetBytes("NMSLRPL2");
        private static readonly byte[] MagicV1 = Encoding.ASCII.GetBytes("NMSLRPL1");

        public ReplayHeader Header = new ReplayHeader();
        public List<ReplayFrame> Frames = new List<ReplayFrame>();

        public byte[] ToGzipBytes()
        {
            using (var ms = new MemoryStream())
            {
                using (var gz = new GZipStream(ms, CompressionMode.Compress, leaveOpen: true))
                using (var w = new BinaryWriter(gz, Encoding.UTF8))
                {
                    w.Write(MagicV2);
                    w.Write(Header.Version);
                    w.Write((byte)Header.Mode);
                    w.Write(Header.Player ?? "");
                    w.Write(Header.StartedUnixMs);
                    w.Write(Header.TickHz);
                    w.Write(Header.GameVersion ?? "");
                    w.Write(Header.MapId ?? "");
                    w.Write(Header.DurationMs);
                    w.Write(Header.TimeMs);
                    w.Write(Frames.Count);
                    foreach (var f in Frames)
                        WriteFrame(w, f);
                }
                return ms.ToArray();
            }
        }

        public static ReplayData FromGzipBytes(byte[] gzData)
        {
            using (var ms = new MemoryStream(gzData))
            using (var gz = new GZipStream(ms, CompressionMode.Decompress))
            using (var r = new BinaryReader(gz, Encoding.UTF8))
            {
                byte[] magic = r.ReadBytes(MagicV2.Length);
                if (IsMagic(magic, MagicV1))
                {
                    throw new InvalidDataException(
                        "NMSLRPL1 is no longer supported. Re-record as NMSLRPL2.");
                }
                if (!IsMagic(magic, MagicV2))
                    throw new InvalidDataException("Not an NMSL replay file (expected NMSLRPL2).");

                var data = new ReplayData();
                data.Header.Version = r.ReadByte();
                // Accept v2 (display-track only) and v3 (joint track). Always write v3.
                if (data.Header.Version != 2 && data.Header.Version != CurrentVersion)
                {
                    throw new InvalidDataException(
                        "Unsupported NMSLRPL2 version " + data.Header.Version
                        + " (supported: 2, " + CurrentVersion + ").");
                }
                data.Header.Mode = (GameMode)r.ReadByte();
                data.Header.Player = r.ReadString();
                data.Header.StartedUnixMs = r.ReadInt64();
                data.Header.TickHz = r.ReadSingle();
                data.Header.GameVersion = r.ReadString();
                data.Header.MapId = r.ReadString();
                data.Header.DurationMs = r.ReadInt64();
                data.Header.TimeMs = r.ReadInt64();
                int count = r.ReadInt32();
                if (count < 0 || count > 50_000_000)
                    throw new InvalidDataException("Invalid replay frame count: " + count);
                data.Frames = new List<ReplayFrame>(count);
                for (int i = 0; i < count; i++)
                    data.Frames.Add(ReadFrame(r, data.Header.Version));
                ForwardFillDisplayPose(data.Frames);
                return data;
            }
        }

        public void SaveFile(string path)
        {
            File.WriteAllBytes(path, ToGzipBytes());
        }

        public static ReplayData LoadFile(string path)
        {
            return FromGzipBytes(File.ReadAllBytes(path));
        }

        /// <summary>
        /// Index of the nearest TELEPORT at or before <paramref name="frameIndex"/>,
        /// or -1 if none. Used for scrub/seek keyframes.
        /// </summary>
        public int FindPriorTeleport(int frameIndex)
        {
            if (Frames == null || Frames.Count == 0)
                return -1;
            int i = frameIndex;
            if (i >= Frames.Count)
                i = Frames.Count - 1;
            for (; i >= 0; i--)
            {
                if (Frames[i].Cmd == ReplayCmdType.Teleport)
                    return i;
            }
            return -1;
        }

        private static void WriteFrame(BinaryWriter w, ReplayFrame f)
        {
            w.Write((byte)f.Cmd);
            w.Write(f.HingeMotorSpeed);
            w.Write(f.SliderMotorSpeed);
            if (f.Cmd != ReplayCmdType.Teleport)
            {
                // v3 INPUT: joint state (drive) + pot/tip display track.
                w.Write(f.HingePos);
                w.Write(f.SliderPos);
                w.Write(f.PotX); w.Write(f.PotY); w.Write(f.PotRotDeg);
                w.Write(f.HammerX); w.Write(f.HammerY);
                return;
            }
            w.Write(f.PlayerPosX); w.Write(f.PlayerPosY); w.Write(f.PlayerPosZ);
            w.Write(f.PlayerRotX); w.Write(f.PlayerRotY); w.Write(f.PlayerRotZ); w.Write(f.PlayerRotW);
            for (int i = 0; i < RbCount; i++)
            {
                RbSnapshot rb = f.GetRb(i);
                w.Write(rb.PosX); w.Write(rb.PosY);
                w.Write(rb.VelX); w.Write(rb.VelY);
                w.Write(rb.AngVel);
                w.Write(rb.Angle);
            }
            w.Write(f.HingePos); w.Write(f.HingeVel);
            w.Write(f.SliderPos); w.Write(f.SliderVel);
        }

        private static ReplayFrame ReadFrame(BinaryReader r, byte version)
        {
            var f = new ReplayFrame();
            f.Cmd = (ReplayCmdType)r.ReadByte();
            f.HingeMotorSpeed = r.ReadSingle();
            f.SliderMotorSpeed = r.ReadSingle();
            if (f.Cmd != ReplayCmdType.Teleport)
            {
                // v3+ INPUT: jointAngle + jointTranslation before pot/tip display.
                // v2 INPUT: pot/tip only (HasJoints left false for tip-IK fallback).
                if (version >= 3)
                {
                    f.HingePos = r.ReadSingle();
                    f.SliderPos = r.ReadSingle();
                }
                f.PotX = r.ReadSingle();
                f.PotY = r.ReadSingle();
                f.PotRotDeg = r.ReadSingle();
                f.HammerX = r.ReadSingle();
                f.HammerY = r.ReadSingle();
                return f;
            }
            f.PlayerPosX = r.ReadSingle(); f.PlayerPosY = r.ReadSingle(); f.PlayerPosZ = r.ReadSingle();
            f.PlayerRotX = r.ReadSingle(); f.PlayerRotY = r.ReadSingle(); f.PlayerRotZ = r.ReadSingle(); f.PlayerRotW = r.ReadSingle();
            for (int i = 0; i < RbCount; i++)
            {
                var rb = new RbSnapshot
                {
                    PosX = r.ReadSingle(),
                    PosY = r.ReadSingle(),
                    VelX = r.ReadSingle(),
                    VelY = r.ReadSingle(),
                    AngVel = r.ReadSingle(),
                    Angle = r.ReadSingle(),
                };
                f.SetRb(i, rb);
            }
            f.HingePos = r.ReadSingle(); f.HingeVel = r.ReadSingle();
            f.SliderPos = r.ReadSingle(); f.SliderVel = r.ReadSingle();
            return f;
        }

        /// <summary>
        /// Carry last known pot/tip/joint display forward across INPUT ticks that have
        /// no display sample (in-memory MakeInput without fields set).
        /// </summary>
        private static void ForwardFillDisplayPose(List<ReplayFrame> frames)
        {
            if (frames == null || frames.Count == 0)
                return;
            float potX = 0, potY = 0, potRot = 0, hamX = 0, hamY = 0;
            float hinge = 0, slider = 0;
            bool have = false;
            for (int i = 0; i < frames.Count; i++)
            {
                ReplayFrame f = frames[i];
                if (f.Cmd == ReplayCmdType.Teleport)
                {
                    potX = f.PotX;
                    potY = f.PotY;
                    potRot = f.PotRotDeg;
                    hamX = f.HammerX;
                    hamY = f.HammerY;
                    hinge = f.HingePos;
                    slider = f.SliderPos;
                    have = true;
                }
                else
                {
                    bool hasDisplay = f.PotX != 0f || f.PotY != 0f
                        || f.HammerX != 0f || f.HammerY != 0f
                        || f.PotRotDeg != 0f
                        || f.HingePos != 0f || f.SliderPos != 0f;
                    if (hasDisplay)
                    {
                        potX = f.PotX;
                        potY = f.PotY;
                        potRot = f.PotRotDeg;
                        hamX = f.HammerX;
                        hamY = f.HammerY;
                        hinge = f.HingePos;
                        slider = f.SliderPos;
                        have = true;
                    }
                    else if (have)
                    {
                        f.PotX = potX;
                        f.PotY = potY;
                        f.PotRotDeg = potRot;
                        f.HammerX = hamX;
                        f.HammerY = hamY;
                        f.HingePos = hinge;
                        f.SliderPos = slider;
                        frames[i] = f;
                    }
                }
            }
        }

        private static bool IsMagic(byte[] got, byte[] expect)
        {
            if (got == null || got.Length < expect.Length)
                return false;
            for (int i = 0; i < expect.Length; i++)
            {
                if (got[i] != expect[i])
                    return false;
            }
            return true;
        }
    }
}
