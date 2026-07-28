using System;
using System.Collections.Generic;
using System.Text;
using NMSL.Shared;
using UnityEngine;

namespace NMSL.Mod
{
    /// <summary>
    /// Ephemeral in-game chat. Draw-only OnGUI (labels + textures only — never
    /// TextField / FocusControl / BeginScrollView / Button, which steal keyboard
    /// from Rewired and break modpack T / Ctrl+M / Ctrl+R).
    /// Open with <b>Y</b> when connected. Enter sends, Esc closes.
    /// </summary>
    internal sealed class InGameChat
    {
        private const int MaxLines = 80;
        private const int MaxVisibleCollapsed = 5;
        private const int MaxVisibleExpanded = 14;
        private const int MaxDraftChars = 200;
        private const float MessageLifeSec = 7f;
        private const float MessageFadeSec = 1.6f;
        private const float TipLifeSec = 4f;

        private struct Line
        {
            public string Display;
            public Color Color;
            public float SpawnTime;
            public float LifeSec;
        }

        private readonly List<Line> _lines = new List<Line>(MaxLines);
        private readonly StringBuilder _draft = new StringBuilder(64);
        private bool _open;
        /// <summary>How many lines from the bottom are scrolled up (0 = newest visible).</summary>
        private int _historyScroll;
        private GUIStyle _lineStyle;
        private GUIStyle _draftStyle;
        private Texture2D _panelTex;
        private bool _stylesReady;
        private Rect _lastPanelRect;

        public bool IsComposing { get { return _open; } }

        public void Push(string from, string text, bool isServer)
        {
            if (string.IsNullOrEmpty(text))
                return;
            string who = isServer || string.IsNullOrEmpty(from) ? "SERVER" : from;
            _lines.Add(new Line
            {
                Display = who + ": " + text,
                Color = isServer
                    ? new Color(0.91f, 0.70f, 0.22f, 1f)
                    : new Color(0.91f, 0.92f, 0.95f, 1f),
                SpawnTime = Time.unscaledTime,
                LifeSec = isServer ? TipLifeSec : MessageLifeSec,
            });
            while (_lines.Count > MaxLines)
                _lines.RemoveAt(0);
            if (_open)
                _historyScroll = 0; // jump to newest
        }

        public void PushTip(string text)
        {
            Push("SYSTEM", text, true);
        }

        /// <summary>Input only. Safe from Update. Never touches GUI.* focus.</summary>
        public void Tick(bool canSend, Func<string, bool> send)
        {
            try
            {
                if (!canSend)
                {
                    if (_open)
                        CloseCompose();
                    return;
                }

                if (!_open)
                {
                    // Y opens chat. Ignore with modifiers so Ctrl/Alt/Shift+Y stay free.
                    if (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)
                        || Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt)
                        || Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)
                        || Input.GetKey(KeyCode.Tab))
                        return;
                    if (Input.GetKeyDown(KeyCode.Y))
                    {
                        _open = true;
                        _draft.Length = 0;
                        _historyScroll = 0;
                    }
                    return;
                }

                // --- composing: only then do we touch keys for chat ---
                if (Input.GetKeyDown(KeyCode.Escape))
                {
                    CloseCompose();
                    return;
                }

                if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))
                {
                    TrySend(send);
                    return;
                }

                // History scroll: PageUp/PageDown / Up/Down only (never steal mouse wheel
                // from game zoom / spectator camera).
                if (Input.GetKeyDown(KeyCode.PageUp) || Input.GetKeyDown(KeyCode.UpArrow))
                    _historyScroll = Mathf.Min(_historyScroll + 3, Math.Max(0, _lines.Count - 1));
                if (Input.GetKeyDown(KeyCode.PageDown) || Input.GetKeyDown(KeyCode.DownArrow))
                    _historyScroll = Mathf.Max(0, _historyScroll - 3);

                // Optional wheel only when cursor is over the chat panel.
                float wheel = Input.mouseScrollDelta.y;
                if (Mathf.Abs(wheel) > 0.01f && _lastPanelRect.Contains(FlipMouse(Input.mousePosition)))
                    _historyScroll = Mathf.Clamp(_historyScroll + (wheel > 0 ? 2 : -2), 0, Math.Max(0, _lines.Count - 1));

                string chars = Input.inputString;
                if (string.IsNullOrEmpty(chars))
                    return;
                string next = ChatDraft.ApplyInputString(_draft.ToString(), chars, MaxDraftChars);
                _draft.Length = 0;
                _draft.Append(next);
            }
            catch
            {
                // never break the game loop
            }
        }

        /// <summary>Draw only — labels and solid rects. No interactive IMGUI controls.</summary>
        public void OnGUI()
        {
            try
            {
                // Reset any leftover IMGUI control state so we never leave hotControl set.
                GUIUtility.hotControl = 0;
                GUIUtility.keyboardControl = 0;

                EnsureStyles();
                float now = Time.unscaledTime;
                Prune(now);

                if (_open)
                {
                    DrawExpanded();
                    return;
                }

                DrawCollapsedToasts(now);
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

        private void DrawCollapsedToasts(float now)
        {
            var visible = new List<Line>(MaxVisibleCollapsed);
            for (int i = _lines.Count - 1; i >= 0 && visible.Count < MaxVisibleCollapsed; i--)
            {
                if (now - _lines[i].SpawnTime >= _lines[i].LifeSec)
                    continue;
                visible.Add(_lines[i]);
            }
            visible.Reverse();
            if (visible.Count == 0)
            {
                _lastPanelRect = default(Rect);
                return;
            }

            float scale = Mathf.Clamp(Screen.height / 1080f, 0.75f, 1.5f);
            float pad = 12f * scale;
            float width = Mathf.Min(480f * scale, Screen.width * 0.4f);
            float lineH = 17f * scale;
            float histH = visible.Count * lineH + 8f * scale;
            var area = new Rect(pad, Screen.height - histH - pad - 8f * scale, width, histH);
            _lastPanelRect = area;
            GUI.DrawTexture(area, _panelTex);
            float ly = area.y + 4f * scale;
            for (int i = 0; i < visible.Count; i++)
            {
                var ln = visible[i];
                float age = now - ln.SpawnTime;
                float fadeStart = ln.LifeSec - MessageFadeSec;
                float alpha = age < fadeStart
                    ? 1f
                    : Mathf.Clamp01(1f - (age - fadeStart) / MessageFadeSec);
                var prev = GUI.color;
                GUI.color = new Color(ln.Color.r, ln.Color.g, ln.Color.b, alpha);
                _lineStyle.normal.textColor = GUI.color;
                GUI.Label(new Rect(area.x + 8f * scale, ly, area.width - 16f * scale, lineH),
                    ln.Display, _lineStyle);
                GUI.color = prev;
                ly += lineH;
            }
        }

        private void DrawExpanded()
        {
            float scale = Mathf.Clamp(Screen.height / 1080f, 0.75f, 1.5f);
            float pad = 12f * scale;
            float width = Mathf.Min(520f * scale, Screen.width * 0.45f);
            float lineH = 18f * scale;
            float draftH = 26f * scale;
            float headerH = 20f * scale;
            float viewH = MaxVisibleExpanded * lineH;
            float height = headerH + viewH + draftH + pad * 2f;
            var area = new Rect(pad, Screen.height - height - pad - 8f * scale, width, height);
            _lastPanelRect = area;
            GUI.DrawTexture(area, _panelTex);

            GUI.Label(new Rect(area.x + 8f * scale, area.y + 4f * scale, area.width - 16f * scale, headerH),
                "CHAT  ·  PgUp/PgDn scroll  ·  Enter send  ·  Esc close", _draftStyle);

            // Manual history window (no BeginScrollView — it steals hotControl).
            int end = _lines.Count - _historyScroll;
            if (end < 0) end = 0;
            if (end > _lines.Count) end = _lines.Count;
            int start = end - MaxVisibleExpanded;
            if (start < 0) start = 0;

            float ly = area.y + headerH + 6f * scale;
            for (int i = start; i < end; i++)
            {
                var ln = _lines[i];
                _lineStyle.normal.textColor = ln.Color;
                GUI.Label(new Rect(area.x + 8f * scale, ly, area.width - 16f * scale, lineH),
                    ln.Display, _lineStyle);
                ly += lineH;
            }

            string shown = _draft.Length == 0 ? "Say: _" : "Say: " + _draft + "_";
            GUI.Label(new Rect(area.x + 8f * scale, area.yMax - draftH - 6f * scale,
                area.width - 16f * scale, draftH), shown, _draftStyle);
        }

        /// <summary>IMGUI Y is top-down; Input.mousePosition is bottom-up.</summary>
        private static Vector2 FlipMouse(Vector3 mouse)
        {
            return new Vector2(mouse.x, Screen.height - mouse.y);
        }

        private void Prune(float now)
        {
            if (_open)
                return; // keep full history while typing
            for (int i = _lines.Count - 1; i >= 0; i--)
            {
                if (now - _lines[i].SpawnTime >= MessageLifeSec + 0.5f)
                    _lines.RemoveAt(i);
            }
            while (_lines.Count > MaxLines)
                _lines.RemoveAt(0);
        }

        private void TrySend(Func<string, bool> send)
        {
            string text = _draft.ToString().Trim();
            if (text.Length == 0)
            {
                CloseCompose();
                return;
            }
            if (text.Length > MaxDraftChars)
                text = text.Substring(0, MaxDraftChars);
            bool ok = send != null && send(text);
            if (!ok)
                PushTip("Not connected — message not sent.");
            _draft.Length = 0;
            _historyScroll = 0;
            // Close after send so game keys (T, Ctrl+M, Ctrl+R) work immediately.
            CloseCompose();
        }

        private void CloseCompose()
        {
            _open = false;
            _draft.Length = 0;
            _historyScroll = 0;
        }

        private void EnsureStyles()
        {
            if (_stylesReady)
                return;
            _stylesReady = true;
            _panelTex = Solid(new Color(0.07f, 0.09f, 0.12f, 0.72f));

            _lineStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                wordWrap = false,
                alignment = TextAnchor.MiddleLeft,
                clipping = TextClipping.Clip,
            };
            _lineStyle.normal.textColor = Color.white;

            _draftStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleLeft,
                clipping = TextClipping.Clip,
            };
            _draftStyle.normal.textColor = new Color(1f, 0.55f, 0.2f, 1f);
        }

        private static Texture2D Solid(Color c)
        {
            var t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            t.SetPixels(new[] { c, c, c, c });
            t.Apply(false, true);
            return t;
        }
    }
}
