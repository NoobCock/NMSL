using System.Collections.Generic;
using NMSL.Shared.Dto;
using UnityEngine;

namespace NMSL.Mod
{
    /// <summary>One row in the hold-Tab player tablist.</summary>
    internal sealed class TabPlayer
    {
        public string Name = "";
        public string Division = "";
        public int Elo;
        /// <summary>Milliseconds RTT; -1 unknown.</summary>
        public int DelayMs = -1;
        /// <summary>Short status: YOU, LIVE, READY, LOADING, …</summary>
        public string Status = "";
        public bool IsLocal;
        public bool IsReady;
        /// <summary>v12 procedural avatar; default hashes name.</summary>
        public AvatarSpec Avatar = AvatarSpec.Default;
        /// <summary>When set, tablist draws this texture instead of procedural art.</summary>
        public Texture2D CustomAvatar;
    }

    /// <summary>
    /// Hold-<b>Tab</b> roster overlay: player cards with procedural avatars,
    /// division, Elo, and delay. Hidden the moment Tab is released.
    /// </summary>
    internal sealed class SessionTablist
    {
        private readonly List<TabPlayer> _players = new List<TabPlayer>(8);
        private string _sessionLabel = "";
        private GUIStyle _nameStyle;
        private GUIStyle _metaStyle;
        private GUIStyle _badgeStyle;
        private GUIStyle _titleStyle;
        private GUIStyle _monoStyle;
        private Texture2D _cardTex;
        private Texture2D _dimTex;
        private bool _stylesReady;

        public void Clear()
        {
            _players.Clear();
            _sessionLabel = "";
        }

        public void SetSessionLabel(string label)
        {
            _sessionLabel = label ?? "";
        }

        public void SetPlayers(IList<TabPlayer> players)
        {
            _players.Clear();
            if (players == null)
                return;
            for (int i = 0; i < players.Count; i++)
            {
                if (players[i] != null)
                    _players.Add(players[i]);
            }
        }

        /// <summary>Draw only while Tab is held. Labels/textures only — no IMGUI controls.</summary>
        public void OnGUI(bool visible)
        {
            if (!visible || _players.Count == 0)
                return;
            try
            {
                // Never leave IMGUI hot/keyboard control set (steals game keys).
                GUIUtility.hotControl = 0;
                GUIUtility.keyboardControl = 0;

                EnsureStyles();
                float scale = Mathf.Clamp(Screen.height / 1080f, 0.75f, 1.4f);

                GUI.color = Color.white;
                GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), _dimTex);

                float cardW = 210f * scale;
                float cardH = 220f * scale;
                float gap = 18f * scale;
                int n = _players.Count;
                float totalW = n * cardW + (n - 1) * gap;
                float startX = (Screen.width - totalW) * 0.5f;
                float y = Screen.height * 0.5f - cardH * 0.5f - 10f * scale;

                string title = string.IsNullOrEmpty(_sessionLabel) ? "PLAYERS" : _sessionLabel.ToUpperInvariant();
                GUI.Label(new Rect(0, y - 36f * scale, Screen.width, 28f * scale), title, _titleStyle);
                GUI.Label(new Rect(0, y + cardH + 12f * scale, Screen.width, 20f * scale),
                    "release TAB to hide", _metaStyle);

                for (int i = 0; i < n; i++)
                {
                    float x = startX + i * (cardW + gap);
                    DrawCard(new Rect(x, y, cardW, cardH), _players[i], scale);
                }
            }
            catch
            {
                // never break OnGUI
            }
            finally
            {
                GUI.color = Color.white;
            }
        }

        private void DrawCard(Rect r, TabPlayer p, float scale)
        {
            // Card body
            GUI.DrawTexture(r, _cardTex);

            // Accent top strip (local = orange, else soft blue-grey)
            Color strip = p.IsLocal
                ? new Color(1f, 0.33f, 0f, 1f)
                : new Color(0.35f, 0.45f, 0.6f, 1f);
            var prev = GUI.color;
            GUI.color = strip;
            GUI.DrawTexture(new Rect(r.x, r.y, r.width, 3f * scale), _cardTex);
            GUI.color = prev;

            float pad = 12f * scale;
            float avatar = 72f * scale;
            var avRect = new Rect(r.x + (r.width - avatar) * 0.5f, r.y + pad + 6f * scale, avatar, avatar);
            // Prefer explicit custom texture (uploaded PNG); else AvatarArt
            // (which also checks the local_avatar.png name binding).
            var prevCol = GUI.color;
            GUI.color = Color.white;
            if (p.CustomAvatar != null)
                GUI.DrawTexture(avRect, p.CustomAvatar, ScaleMode.ScaleAndCrop, true);
            else
                AvatarArt.DrawImgui(avRect, p.Name, p.Avatar, _monoStyle);
            GUI.color = prevCol;

            float ty = avRect.yMax + 10f * scale;
            GUI.Label(new Rect(r.x + pad, ty, r.width - pad * 2f, 20f * scale),
                Trunc(p.Name, 14), _nameStyle);
            ty += 22f * scale;

            // Division badge
            string div = string.IsNullOrEmpty(p.Division) ? "—" : p.Division;
            GUI.Label(new Rect(r.x + pad, ty, r.width - pad * 2f, 18f * scale), div, _badgeStyle);
            ty += 20f * scale;

            // Elo + delay
            string elo = p.Elo > 0 ? p.Elo.ToString() : "—";
            string delay = p.DelayMs >= 0 ? p.DelayMs + " ms" : "—";
            GUI.Label(new Rect(r.x + pad, ty, r.width - pad * 2f, 16f * scale),
                "Elo  " + elo, _metaStyle);
            ty += 16f * scale;
            GUI.Label(new Rect(r.x + pad, ty, r.width - pad * 2f, 16f * scale),
                "Delay  " + delay, _metaStyle);
            ty += 18f * scale;

            // Status
            string st = string.IsNullOrEmpty(p.Status) ? (p.IsLocal ? "YOU" : "") : p.Status;
            if (!string.IsNullOrEmpty(st))
            {
                var stStyle = _badgeStyle;
                Color old = stStyle.normal.textColor;
                stStyle.normal.textColor = p.IsReady || p.IsLocal
                    ? new Color(0.25f, 0.75f, 0.45f, 1f)
                    : new Color(0.91f, 0.70f, 0.22f, 1f);
                GUI.Label(new Rect(r.x + pad, ty, r.width - pad * 2f, 16f * scale), st.ToUpperInvariant(), stStyle);
                stStyle.normal.textColor = old;
            }
        }

        private static string Trunc(string s, int max)
        {
            if (string.IsNullOrEmpty(s) || s.Length <= max)
                return s ?? "";
            return s.Substring(0, max - 1) + "…";
        }

        private void EnsureStyles()
        {
            if (_stylesReady)
                return;
            _stylesReady = true;
            _cardTex = Solid(new Color(0.10f, 0.12f, 0.16f, 0.94f));
            _dimTex = Solid(new Color(0.04f, 0.05f, 0.07f, 0.55f));

            _titleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 14,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
            };
            _titleStyle.normal.textColor = new Color(0.91f, 0.92f, 0.95f, 0.9f);

            _nameStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 14,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                clipping = TextClipping.Clip,
            };
            _nameStyle.normal.textColor = Color.white;

            _metaStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                alignment = TextAnchor.MiddleCenter,
            };
            _metaStyle.normal.textColor = new Color(0.56f, 0.60f, 0.69f, 1f);

            _badgeStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
            };
            _badgeStyle.normal.textColor = new Color(1f, 0.4f, 0.1f, 1f);

            _monoStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 22,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
            };
            // Game GUI skins often put an opaque background on labels — that
            // painted over the avatar art. Force a clean text-only style.
            _monoStyle.normal.background = null;
            _monoStyle.hover.background = null;
            _monoStyle.active.background = null;
            _monoStyle.focused.background = null;
            _monoStyle.onNormal.background = null;
            _monoStyle.normal.textColor = Color.white;
            _monoStyle.padding = new RectOffset(0, 0, 0, 0);
            _monoStyle.margin = new RectOffset(0, 0, 0, 0);

            // Same for other label styles used on the card.
            _nameStyle.normal.background = null;
            _metaStyle.normal.background = null;
            _badgeStyle.normal.background = null;
            _titleStyle.normal.background = null;
        }

        private static Texture2D Solid(Color c)
        {
            var t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            t.hideFlags = HideFlags.HideAndDontSave;
            t.SetPixels(new[] { c, c, c, c });
            // Leave readable — makeNoLongerReadable breaks GUI.DrawTexture on some builds.
            t.Apply(false, false);
            t.filterMode = FilterMode.Bilinear;
            t.wrapMode = TextureWrapMode.Clamp;
            return t;
        }
    }
}
