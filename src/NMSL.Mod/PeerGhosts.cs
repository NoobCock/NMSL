using System.Collections.Generic;
using System.Globalization;
using BepInEx.Logging;
using NMSL.Shared.Protocol;
using NMSL.Shared.Replay;
using UnityEngine;

namespace NMSL.Mod
{
    /// <summary>
    /// Free-roam peer manager (v5 rooms): one tinted GhostRenderer per room
    /// peer, fed by RoomRoster / RoomPeerPos / RoomPeerLeft and played back on
    /// a per-peer delayed clock exactly like the duel opponent ghost (delay
    /// max(50 ms, 2.5 packet periods) so interpolation always has a segment
    /// under TCP bursts). Ghosts spawn lazily on the first position sample
    /// (cloning needs a located local player), die naturally on scene reloads
    /// and respawn on the next sample. Hard cap of 8 rendered peers. When the
    /// room has collision enabled the ghosts are spawned in GhostRenderer's
    /// physical mode (non-trigger colliders kept, bodies kinematic). All Unity
    /// access happens on the main thread via NmslRuntime.
    /// </summary>
    internal sealed class PeerGhosts
    {
        /// <summary>Maximum rendered peers (matches the default room size).</summary>
        public const int MaxPeers = 8;

        /// <summary>Eight distinguishable hues, assigned round-robin as peers register.</summary>
        private static readonly Color[] Palette =
        {
            new Color(0.95f, 0.30f, 0.30f), // red
            new Color(1.00f, 0.60f, 0.15f), // orange
            new Color(0.95f, 0.88f, 0.25f), // yellow
            new Color(0.35f, 0.85f, 0.40f), // green
            new Color(0.30f, 0.85f, 0.90f), // cyan
            new Color(0.35f, 0.55f, 0.95f), // blue
            new Color(0.70f, 0.45f, 0.95f), // purple
            new Color(0.95f, 0.50f, 0.80f), // pink
        };

        private sealed class Peer
        {
            public byte Id;
            public string Username = "Peer";
            public Color Tint;
            public GhostRenderer Ghost;   // created on first pos sample
            public float NewestT = -1f;   // newest received stream time
            public float Clock = -1f;     // delayed playback clock
            public float LastPotY;        // latest altitude for the HUD legend
            public bool HasPos;
        }

        private readonly ManualLogSource _log;
        private readonly List<Peer> _peers = new List<Peer>(MaxPeers);
        private int _nextTintIndex;
        private bool _physical;
        private float _delaySec = 0.15f;

        public PeerGhosts(ManualLogSource log)
        {
            _log = log;
        }

        /// <summary>Tracked peer count (spawned or awaiting their first pos).</summary>
        public int Count
        {
            get { return _peers.Count; }
        }

        /// <summary>Set per session at HelloAck: the room's collision mode and the
        /// rate-derived interpolation delay (max(50 ms, 2.5/rate)).</summary>
        public void Configure(bool physicalColliders, float delaySec)
        {
            _physical = physicalColliders;
            _delaySec = delaySec;
        }

        /// <summary>
        /// Full membership snapshot (receiver excluded): register unknown peers,
        /// refresh usernames, drop peers no longer present. Returns the tracked
        /// peer count.
        /// </summary>
        public int ApplyRoster(RoomRoster roster)
        {
            List<RoomPeerEntry> entries = roster.Peers ?? new List<RoomPeerEntry>();
            // remove peers absent from the roster (their ghost despawns)
            for (int i = _peers.Count - 1; i >= 0; i--)
            {
                bool present = false;
                for (int j = 0; j < entries.Count; j++)
                {
                    if (entries[j].PeerId == _peers[i].Id)
                    {
                        present = true;
                        break;
                    }
                }
                if (!present)
                    RemoveAt(i, "left roster");
            }
            // add / rename the rest (cap applies)
            for (int j = 0; j < entries.Count; j++)
            {
                RoomPeerEntry e = entries[j];
                Peer p = Find(e.PeerId);
                if (p == null)
                {
                    p = AddPeer(e.PeerId, e.Username);
                    if (p == null)
                    {
                        _log.LogWarning("room roster exceeds the " + MaxPeers
                            + "-peer render cap; peer " + e.PeerId + " (" + e.Username
                            + ") is not rendered.");
                        continue;
                    }
                }
                if (!string.IsNullOrEmpty(e.Username))
                    p.Username = e.Username;
            }
            return _peers.Count;
        }

        /// <summary>
        /// One relayed position sample. Registers the peer if the sample raced
        /// ahead of the roster, spawns the ghost lazily (needs a located local
        /// player to clone) and pushes the pose into its interpolation buffer.
        /// </summary>
        public void OnPeerPos(RoomPeerPos msg, PlayerLocator locator, bool canSpawn)
        {
            Peer p = Find(msg.PeerId);
            if (p == null)
            {
                // pos raced ahead of the roster refresh; register ad-hoc
                p = AddPeer(msg.PeerId, "Peer " + msg.PeerId);
                if (p == null)
                    return; // over the render cap (warned at roster time)
            }
            p.HasPos = true;
            p.LastPotY = msg.PotY;

            if (p.Ghost == null)
                // Ghost stays silent — vanilla mixer only on the live player.
                p.Ghost = new GhostRenderer(_log, p.Tint, _physical);
            if (!p.Ghost.Active)
            {
                // First sample, or a scene reload destroyed the clone: spawn
                // (Spawn clears the pose buffer) and re-anchor the delayed clock.
                if (!canSpawn || !p.Ghost.Spawn(locator))
                    return; // next sample retries once the player is located
                p.Clock = msg.T - _delaySec;
                p.NewestT = -1f;
                _log.LogInfo("peer ghost spawned: " + p.Username + " (id " + p.Id
                    + (_physical ? ", physical" : "") + ").");
            }
            // Stream restart (peer id reused / peer clock reset): drop the stale
            // buffer and snap the playback clock behind the new stream.
            if (p.NewestT >= 0f && msg.T + 1f < p.NewestT)
            {
                p.Ghost.ClearPoses();
                p.Clock = msg.T - _delaySec;
                p.NewestT = -1f;
                _log.LogInfo("peer stream reset (id " + p.Id + "); playback clock re-anchored.");
            }
            if (msg.T > p.NewestT)
                p.NewestT = msg.T;
            p.Ghost.PushPose(msg.T, new LivePose
            {
                PotX = msg.PotX,
                PotY = msg.PotY,
                PotRotDeg = msg.PotRotDeg,
                HammerX = msg.HammerX,
                HammerY = msg.HammerY,
            });
        }

        /// <summary>Despawn and forget one peer.</summary>
        public void OnPeerLeft(byte peerId)
        {
            for (int i = 0; i < _peers.Count; i++)
            {
                if (_peers[i].Id == peerId)
                {
                    RemoveAt(i, "peer left");
                    return;
                }
            }
        }

        /// <summary>
        /// Advance every live ghost on its smoothed delayed clock (same scheme
        /// as the duel opponent ghost: hard snap on gross drift, gentle pull
        /// otherwise). Call once per frame with unscaled delta time.
        /// </summary>
        public void Tick(float dt)
        {
            for (int i = 0; i < _peers.Count; i++)
            {
                Peer p = _peers[i];
                if (p.Ghost == null || !p.Ghost.Active || p.NewestT < 0f)
                    continue;
                p.Clock += dt;
                float target = p.NewestT - _delaySec;
                float drift = target - p.Clock;
                if (Mathf.Abs(drift) > 0.5f)
                    p.Clock = target;
                else
                    p.Clock += drift * 0.1f;
                p.Ghost.Tick(p.Clock);
            }
        }

        /// <summary>Tint-colored legend labels: username + live altitude ("-" before
        /// the first sample). Index-aligned with LegendColors.</summary>
        public string[] LegendLabels()
        {
            var labels = new string[_peers.Count];
            for (int i = 0; i < _peers.Count; i++)
            {
                Peer p = _peers[i];
                labels[i] = p.HasPos
                    ? string.Format(CultureInfo.InvariantCulture, "{0} {1:0}", p.Username, p.LastPotY)
                    : p.Username + " -";
            }
            return labels;
        }

        public Color[] LegendColors()
        {
            var colors = new Color[_peers.Count];
            for (int i = 0; i < _peers.Count; i++)
                colors[i] = _peers[i].Tint;
            return colors;
        }

        /// <summary>
        /// Live peer heights for the multiplayer altitude bar. Prefers the
        /// interpolated ghost pot Y (smooth) over the last raw packet.
        /// </summary>
        public int FillHeightMarkers(float[] altitudesY, Color[] colors)
        {
            if (altitudesY == null || colors == null)
                return 0;
            int n = 0;
            int cap = Mathf.Min(_peers.Count, Mathf.Min(altitudesY.Length, colors.Length));
            for (int i = 0; i < cap; i++)
            {
                Peer p = _peers[i];
                if (p == null || !p.HasPos)
                    continue;
                float y = p.LastPotY;
                if (p.Ghost != null && p.Ghost.Active)
                    y = p.Ghost.PotY; // delayed-interpolated pose
                altitudesY[n] = y;
                colors[n] = p.Tint;
                n++;
            }
            return n;
        }

        /// <summary>Despawn every ghost and forget all peers (session end).</summary>
        public void DestroyAll()
        {
            for (int i = 0; i < _peers.Count; i++)
            {
                if (_peers[i].Ghost != null)
                    _peers[i].Ghost.Destroy();
            }
            _peers.Clear();
            _nextTintIndex = 0;
        }

        private Peer Find(byte peerId)
        {
            for (int i = 0; i < _peers.Count; i++)
            {
                if (_peers[i].Id == peerId)
                    return _peers[i];
            }
            return null;
        }

        /// <summary>Null when the render cap is reached.</summary>
        private Peer AddPeer(byte peerId, string username)
        {
            if (_peers.Count >= MaxPeers)
                return null;
            var p = new Peer
            {
                Id = peerId,
                Username = string.IsNullOrEmpty(username) ? "Peer " + peerId : username,
                Tint = Palette[_nextTintIndex % Palette.Length],
            };
            _nextTintIndex++;
            _peers.Add(p);
            return p;
        }

        private void RemoveAt(int index, string why)
        {
            Peer p = _peers[index];
            if (p.Ghost != null)
                p.Ghost.Destroy();
            _peers.RemoveAt(index);
            _log.LogInfo("peer removed (" + why + "): " + p.Username + " (id " + p.Id + ").");
        }
    }
}
