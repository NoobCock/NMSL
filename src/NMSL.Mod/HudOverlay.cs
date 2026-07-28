using System;
using UnityEngine;
using UnityEngine.UI;

namespace NMSL.Mod
{
    /// <summary>Corner preference kept for BepInEx config compatibility (minimal timer is top-center).</summary>
    public enum HudCorner
    {
        TopLeft,
        TopRight,
        BottomLeft,
        BottomRight,
    }

    /// <summary>
    /// Minimal always-on climb HUD: top timer + state pill, right altitude bar,
    /// center flashes, spectate/roam strips. Full player roster lives on hold-Tab
    /// (<see cref="SessionTablist"/>), not here.
    /// </summary>
    internal sealed class HudOverlay
    {
        private static readonly Color BgDeep = Rgba(0x0C, 0x0F, 0x14, 0x99);
        private static readonly Color CardColor = Rgba(0x1A, 0x20, 0x2C, 0xE8);
        private static readonly Color AccentColor = Rgba(0xFF, 0x55, 0x00, 0xFF);
        private static readonly Color TextMain = Rgba(0xE8, 0xEC, 0xF3, 0xFF);
        private static readonly Color Subtext = Rgba(0x8E, 0x9A, 0xAF, 0xFF);
        private static readonly Color Danger = Rgba(0xE5, 0x48, 0x4D, 0xFF);
        private static readonly Color Success = Rgba(0x3F, 0xBF, 0x6F, 0xFF);
        private static readonly Color Warn = Rgba(0xE8, 0xB3, 0x39, 0xFF);

        private const float BarMinY = -3f;
        private const float BarMaxY = 475f;
        private const float BarFinishY = 470f;
        private static readonly float[] BarZoneTicks = { 7f, 82f, 123f, 162f, 216f, 249f, 281f, 317f, 359f };
        private const float MarkerUpdateInterval = 0.1f;
        private const float SettingsPollInterval = 1f;

        private GameObject _root;
        private Canvas _canvas;
        private Font _font;
        private bool _buildFailed;
        private GameObject _contents;

        private GameObject _timerCluster;
        private Text _minTimerText;
        private Text _minStateText;
        private Image _minStatePill;
        private Text _centerBigText;
        private Text _centerBannerText;
        private GameObject _youMarker, _oppMarker;
        private RectTransform _youMarkerRect, _oppMarkerRect;
        private Text _oppMarkerLabel;
        private GameObject _altitudeBarRoot;
        /// <summary>Extra peer height markers (free-roam multiplayer).</summary>
        private const int PeerMarkerSlots = 8;
        private readonly GameObject[] _peerMarkers = new GameObject[PeerMarkerSlots];
        private readonly RectTransform[] _peerMarkerRects = new RectTransform[PeerMarkerSlots];
        private readonly Image[] _peerMarkerFills = new Image[PeerMarkerSlots];
        private readonly float[] _peerTargetNorm = new float[PeerMarkerSlots];
        private readonly float[] _peerShownNorm = new float[PeerMarkerSlots];
        private readonly bool[] _peerVisible = new bool[PeerMarkerSlots];
        private int _peerMarkerCount;

        private const int SpectateLegendSlots = 4;
        private GameObject _spectateStrip;
        private Text _spectateStatusText;
        private readonly Text[] _spectateLegendTexts = new Text[SpectateLegendSlots];

        private GameObject _inspectorCard;
        private Text _inspectorText;

        private const int RoamLegendSlots = 8;
        private GameObject _roamStrip;
        private Text _roamStatusText;
        private readonly Text[] _roamLegendTexts = new Text[RoamLegendSlots];

        private string _valState = "", _valTimer = "", _valCenter = "", _valOppName = "Opponent";
        private bool _valSpectateVisible;
        private string _valSpectateStatus = "";
        private string[] _valSpectateLegend;
        private Color[] _valSpectateColors;
        private bool _valInspectorVisible;
        private string _valInspectorText = "";
        private string _valRoamStatus = "";
        private string[] _valRoamLegend;
        private Color[] _valRoamColors;

        private float _bScale = 1f;
        private float _nextSettingsPoll;
        private float _youTargetNorm, _youShownNorm;
        private bool _youVisible;
        private float _oppTargetNorm, _oppShownNorm;
        private bool _oppVisible;


        // Kept for API compatibility with runtime setters (no panel to show them on).
        private string _valTitle = "", _valAltitude = "", _valOpponent = "", _valBanner = "";
        private string _valResult = "", _valError = "", _valConnection = "";

        public HudOverlay(Transform parent)
        {
            try
            {
                _font = LoadFont();
                _root = new GameObject("NMSL.HUD");
                _root.transform.SetParent(parent, false);
                _canvas = _root.AddComponent<Canvas>();
                _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                _canvas.sortingOrder = 30000;
                var scaler = _root.AddComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(1920f, 1080f);
                scaler.matchWidthOrHeight = 0.5f;
                BuildContents();
            }
            catch (Exception ex)
            {
                _buildFailed = true;
                if (NmslPlugin.Log != null)
                    NmslPlugin.Log.LogError("HUD build failed: " + ex);
            }
        }

        public string Title { set { _valTitle = value ?? ""; } }

        /// <summary>
        /// Session state label (stored for debug). Not shown as a permanent top-center
        /// pill — that fought the climb view; use hold-Tab roster instead.
        /// </summary>
        public string StateText
        {
            set
            {
                _valState = value ?? "";
                // Keep pill permanently hidden.
                if (_minStatePill != null)
                    _minStatePill.gameObject.SetActive(false);
                if (_minStateText != null)
                    _minStateText.gameObject.SetActive(false);
            }
        }

        public string ConnectionText { set { _valConnection = value ?? ""; } }
        public string OpponentText { set { _valOpponent = value ?? ""; } }

        public string ClockText
        {
            set
            {
                _valTimer = value ?? "";
                SetText(_minTimerText, _valTimer);
                ApplyMinimalVisibility();
            }
        }

        /// <summary>
        /// Hide the entire top-center timer cluster (free roam has no session timer —
        /// otherwise a blank rectangle remains).
        /// </summary>
        public void SetTimerClusterVisible(bool visible)
        {
            if (_timerCluster != null && _timerCluster.activeSelf != visible)
                _timerCluster.SetActive(visible);
        }

        /// <summary>Show/hide the right-edge multiplayer height bar track.</summary>
        public void SetAltitudeBarVisible(bool visible)
        {
            if (_altitudeBarRoot != null && _altitudeBarRoot.activeSelf != visible)
                _altitudeBarRoot.SetActive(visible);
        }

        public string AltitudeText { set { _valAltitude = value ?? ""; } }
        public string BannerText { set { _valBanner = value ?? ""; } }
        public string ResultText { set { _valResult = value ?? ""; } }
        public string ErrorText { set { _valError = value ?? ""; } }

        public string CenterText
        {
            set
            {
                _valCenter = value ?? "";
                ApplyCenter();
            }
        }

        public void SetLocalAltitude(float y, bool visible)
        {
            _youTargetNorm = Normalize(y);
            _youVisible = visible;
        }

        public void SetSpectateVisible(bool visible)
        {
            _valSpectateVisible = visible;
            ApplySpectate();
        }

        public void SetSpectateStatus(string status)
        {
            _valSpectateStatus = status ?? "";
            SetText(_spectateStatusText, _valSpectateStatus);
        }

        public void SetSpectateLegend(string[] labels, Color[] colors)
        {
            _valSpectateLegend = labels;
            _valSpectateColors = colors;
            ApplySpectate();
        }

        /// <summary>
        /// Free-roam bottom strip disabled permanently — room peers show on hold-Tab.
        /// Kept as a no-op API so call sites need not change.
        /// </summary>
        public void SetRoamVisible(bool visible)
        {
            if (_roamStrip != null && _roamStrip.activeSelf)
                _roamStrip.SetActive(false);
        }

        public void SetRoamStatus(string status)
        {
            _valRoamStatus = status ?? "";
            SetText(_roamStatusText, _valRoamStatus);
        }

        public void SetRoamLegend(string[] labels, Color[] colors)
        {
            _valRoamLegend = labels;
            _valRoamColors = colors;
            ApplyRoam();
        }

        public void SetInspectorVisible(bool visible)
        {
            _valInspectorVisible = visible;
            ApplyInspector();
        }

        public void SetInspectorText(string text)
        {
            _valInspectorText = text ?? "";
            ApplyInspector();
        }

        public void SetOpponent(string name, float y, bool visible)
        {
            _oppTargetNorm = Normalize(y);
            _oppVisible = visible;
            if (!string.IsNullOrEmpty(name))
                _valOppName = name;
            if (_oppMarkerLabel != null && _oppMarkerLabel.text != _valOppName)
                _oppMarkerLabel.text = _valOppName;
        }

        /// <summary>
        /// Free-roam peer height dots (smooth-lerped). Pass parallel y/color arrays;
        /// count is min(length, 8). Empty / null clears peers.
        /// </summary>
        public void SetPeerAltitudes(float[] altitudesY, Color[] colors)
        {
            int n = 0;
            if (altitudesY != null)
                n = altitudesY.Length;
            if (n > PeerMarkerSlots)
                n = PeerMarkerSlots;
            _peerMarkerCount = n;
            for (int i = 0; i < PeerMarkerSlots; i++)
            {
                if (i < n)
                {
                    _peerTargetNorm[i] = Normalize(altitudesY[i]);
                    _peerVisible[i] = true;
                    if (_peerMarkerFills[i] != null && colors != null && i < colors.Length)
                        _peerMarkerFills[i].color = colors[i];
                }
                else
                {
                    _peerVisible[i] = false;
                }
            }
        }

        public void Tick(float now)
        {
            if (_buildFailed || _canvas == null)
                return;
            try
            {
                bool enabled = NmslPlugin.HudEnabled == null || NmslPlugin.HudEnabled.Value;
                if (_canvas.enabled != enabled)
                    _canvas.enabled = enabled;
                if (!enabled)
                    return;

                // Re-apply visibility every frame so free-roam / timer transitions
                // never leave a blank top rectangle stuck on.
                ApplyMinimalVisibility();

                if (now >= _nextSettingsPoll)
                {
                    _nextSettingsPoll = now + SettingsPollInterval;
                    float s = CfgScale();
                    if (Math.Abs(_bScale - s) > 0.001f)
                    {
                        UnityEngine.Object.Destroy(_contents);
                        _contents = null;
                        BuildContents();
                    }
                }

                // Smooth height markers every frame so multiplayer dots don't stutter.
                float lerp = 1f - Mathf.Exp(-14f * Time.unscaledDeltaTime);

                if (_youMarker != null && _youMarker.activeSelf != _youVisible)
                    _youMarker.SetActive(_youVisible);
                if (_oppMarker != null && _oppMarker.activeSelf != _oppVisible)
                    _oppMarker.SetActive(_oppVisible);

                _youShownNorm = Mathf.Lerp(_youShownNorm, _youTargetNorm, lerp);
                _oppShownNorm = Mathf.Lerp(_oppShownNorm, _oppTargetNorm, lerp);
                if (_youVisible && _youMarkerRect != null)
                    PlaceOnBar(_youMarkerRect, _youShownNorm);
                if (_oppVisible && _oppMarkerRect != null)
                    PlaceOnBar(_oppMarkerRect, _oppShownNorm);

                for (int i = 0; i < PeerMarkerSlots; i++)
                {
                    if (_peerMarkers[i] == null)
                        continue;
                    bool on = _peerVisible[i];
                    if (_peerMarkers[i].activeSelf != on)
                        _peerMarkers[i].SetActive(on);
                    if (!on)
                        continue;
                    _peerShownNorm[i] = Mathf.Lerp(_peerShownNorm[i], _peerTargetNorm[i], lerp);
                    PlaceOnBar(_peerMarkerRects[i], _peerShownNorm[i]);
                }
            }
            catch (Exception ex)
            {
                // Do NOT permanently disable the whole HUD on one bad frame —
                // that made the UI look "completely broken" after a transient NRE.
                if (NmslPlugin.Log != null)
                    NmslPlugin.Log.LogWarning("HUD tick error (continuing): " + ex.Message);
            }
        }

        public void Destroy()
        {
            try
            {
                if (_root != null)
                    UnityEngine.Object.Destroy(_root);
            }
            catch { /* ignore */ }
            _root = null;
            _canvas = null;
        }

        private static Font LoadFont()
        {
            Font font = null;
            try { font = Resources.GetBuiltinResource<Font>("Arial.ttf"); }
            catch { /* fallback */ }
            if (font == null)
                font = Font.CreateDynamicFontFromOSFont(new[] { "Segoe UI", "Arial" }, 16);
            return font;
        }

        private float CfgScale()
        {
            float s = NmslPlugin.HudScale != null ? NmslPlugin.HudScale.Value : 1f;
            return Mathf.Clamp(s, 0.4f, 2.5f);
        }

        private void BuildContents()
        {
            _bScale = CfgScale();
            float s = _bScale;

            _contents = new GameObject("Contents");
            _contents.transform.SetParent(_root.transform, false);
            var stretch = _contents.AddComponent<RectTransform>();
            stretch.anchorMin = Vector2.zero;
            stretch.anchorMax = Vector2.one;
            stretch.offsetMin = Vector2.zero;
            stretch.offsetMax = Vector2.zero;

            BuildMinimal(s);
            BuildCenter(s);
            BuildAltitudeBar(s);
            BuildSpectateStrip(s);
            BuildRoamStrip(s);
            BuildInspectorCard(s);
            ReapplyValues();
        }

        private void BuildMinimal(float s)
        {
            float clusterW = 320f * s;
            float clusterH = 56f * s;
            RectTransform cluster = MakeRect(_contents.transform, "TimerCluster",
                new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -14f * s), new Vector2(clusterW, clusterH));
            _timerCluster = cluster.gameObject;

            // Background only under the digits (hidden with cluster when free roam).
            MakeImage(cluster, "Bg", BgDeep,
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                Vector2.zero, new Vector2(220f * s, 40f * s));

            _minTimerText = MakeText(cluster, "Timer", Round(34f * s), TextMain, TextAnchor.MiddleCenter, true,
                Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f),
                Vector2.zero, Vector2.zero);

            RectTransform pill = MakeRect(cluster, "StatePill",
                new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
                new Vector2(0f, 0f), new Vector2(120f * s, 18f * s));
            _minStatePill = pill.gameObject.AddComponent<Image>();
            _minStatePill.color = new Color(1f, 0.33f, 0f, 0.3f);
            _minStatePill.raycastTarget = false;
            _minStateText = MakeText(pill, "State", Round(10f * s), TextMain, TextAnchor.MiddleCenter, true,
                Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
            pill.gameObject.SetActive(false);
            _timerCluster.SetActive(false); // shown only when a timer string is set
        }

        private void BuildCenter(float s)
        {
            _centerBigText = MakeText(_contents.transform, "CountdownBig", Round(110f * s), AccentColor,
                TextAnchor.MiddleCenter, true,
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(0f, 70f * s), new Vector2(900f, 140f * s));
            _centerBannerText = MakeText(_contents.transform, "ResultBanner", Round(38f * s), TextMain,
                TextAnchor.MiddleCenter, true,
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(0f, 70f * s), new Vector2(1400f, 70f * s));
        }

        private void BuildAltitudeBar(float s)
        {
            float barW = 5f * s;
            RectTransform bar = MakeRect(_contents.transform, "AltitudeBar",
                new Vector2(1f, 0.14f), new Vector2(1f, 0.86f), new Vector2(1f, 0.5f),
                new Vector2(-12f * s, 0f), new Vector2(barW, 0f));

            MakeImage(bar, "TrackBg", BgDeep,
                new Vector2(0.5f, 0f), new Vector2(0.5f, 1f), new Vector2(0.5f, 0.5f),
                Vector2.zero, new Vector2(barW + 5f * s, 0f));
            MakeImage(bar, "Track", Rgba(0x2C, 0x36, 0x48, 0xCC),
                Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f),
                Vector2.zero, Vector2.zero);

            for (int i = 0; i < BarZoneTicks.Length; i++)
            {
                float n = Normalize(BarZoneTicks[i]);
                MakeImage(bar, "Tick" + i, new Color(Subtext.r, Subtext.g, Subtext.b, 0.5f),
                    new Vector2(0f, n), new Vector2(1f, n), new Vector2(0.5f, 0.5f),
                    Vector2.zero, new Vector2(0f, 1f));
            }

            float fn = Normalize(BarFinishY);
            MakeImage(bar, "FinishLine", AccentColor,
                new Vector2(0f, fn), new Vector2(1f, fn), new Vector2(0.5f, 0.5f),
                Vector2.zero, new Vector2(3f * s, 2f * s));

            _altitudeBarRoot = bar.gameObject;

            _youMarkerRect = MakeRect(bar, "YouMarker",
                new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0.5f),
                Vector2.zero, new Vector2(11f * s, 11f * s));
            MakeImage(_youMarkerRect, "Fill", AccentColor,
                Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
            _youMarker = _youMarkerRect.gameObject;
            _youMarker.SetActive(false);

            _oppMarkerRect = MakeRect(bar, "OppMarker",
                new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0.5f),
                Vector2.zero, new Vector2(9f * s, 9f * s));
            MakeImage(_oppMarkerRect, "Fill", Danger,
                Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
            _oppMarkerLabel = MakeText(_oppMarkerRect, "Label", Round(8f * s), Danger, TextAnchor.MiddleRight, false,
                new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(-4f * s, 0f), new Vector2(80f * s, 10f * s));
            _oppMarkerLabel.text = _valOppName;
            _oppMarker = _oppMarkerRect.gameObject;
            _oppMarker.SetActive(false);

            // Free-roam peer dots (tinted per peer).
            for (int i = 0; i < PeerMarkerSlots; i++)
            {
                _peerMarkerRects[i] = MakeRect(bar, "PeerMarker" + i,
                    new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0.5f),
                    Vector2.zero, new Vector2(7f * s, 7f * s));
                _peerMarkerFills[i] = MakeImage(_peerMarkerRects[i], "Fill", Subtext,
                    Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
                _peerMarkers[i] = _peerMarkerRects[i].gameObject;
                _peerMarkers[i].SetActive(false);
            }
        }

        private void BuildSpectateStrip(float s)
        {
            float w = 600f * s;
            float h = 44f * s;
            RectTransform card = MakePanel(_contents.transform, "SpectateStrip", CardColor,
                new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
                new Vector2(0f, 12f * s), new Vector2(w, h));
            MakeImage(card, "AccentTop", AccentColor,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
                Vector2.zero, new Vector2(0f, 2f * s));
            _spectateStatusText = MakeText(card, "Status", Round(13f * s), TextMain, TextAnchor.MiddleCenter, true,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -3f * s), new Vector2(0f, 16f * s));
            for (int i = 0; i < SpectateLegendSlots; i++)
            {
                _spectateLegendTexts[i] = MakeText(card, "Legend" + i, Round(10f * s), Subtext,
                    TextAnchor.MiddleCenter, true,
                    new Vector2(i / (float)SpectateLegendSlots, 0f),
                    new Vector2((i + 1) / (float)SpectateLegendSlots, 0f),
                    new Vector2(0.5f, 0f),
                    new Vector2(0f, 4f * s), new Vector2(0f, 12f * s));
            }
            _spectateStrip = card.gameObject;
            _spectateStrip.SetActive(false);
        }

        private void BuildRoamStrip(float s)
        {
            float w = 640f * s;
            float h = 58f * s;
            RectTransform card = MakePanel(_contents.transform, "RoamStrip", CardColor,
                new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
                new Vector2(0f, 12f * s), new Vector2(w, h));
            MakeImage(card, "AccentTop", Success,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
                Vector2.zero, new Vector2(0f, 2f * s));
            _roamStatusText = MakeText(card, "Status", Round(13f * s), TextMain, TextAnchor.MiddleCenter, true,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -3f * s), new Vector2(0f, 16f * s));
            for (int i = 0; i < RoamLegendSlots; i++)
            {
                int col = i % 4;
                float yOff = i < 4 ? 20f * s : 4f * s;
                _roamLegendTexts[i] = MakeText(card, "Peer" + i, Round(10f * s), Subtext,
                    TextAnchor.MiddleCenter, true,
                    new Vector2(col / 4f, 0f), new Vector2((col + 1) / 4f, 0f),
                    new Vector2(0.5f, 0f),
                    new Vector2(0f, yOff), new Vector2(0f, 12f * s));
            }
            _roamStrip = card.gameObject;
            _roamStrip.SetActive(false); // never shown; hold-Tab is the roster
        }

        private void BuildInspectorCard(float s)
        {
            float w = 340f * s;
            float h = 120f * s;
            RectTransform card = MakePanel(_contents.transform, "InspectorCard", CardColor,
                new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(12f * s, 0f), new Vector2(w, h));
            MakeImage(card, "Accent", AccentColor,
                new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(0f, 0.5f),
                Vector2.zero, new Vector2(3f * s, 0f));
            _inspectorText = MakeText(card, "Data", Round(11f * s), TextMain, TextAnchor.UpperLeft, false,
                Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f),
                Vector2.zero, new Vector2(-20f * s, -12f * s));
            _inspectorCard = card.gameObject;
            _inspectorCard.SetActive(false);
        }

        private void ApplyMinimalVisibility()
        {
            bool hasTimer = !string.IsNullOrEmpty(_valTimer);
            // Hide the whole cluster (incl. blank bg rectangle) when no timer —
            // free roam and idle must not show an empty top bar.
            if (_timerCluster != null && _timerCluster.activeSelf != hasTimer)
                _timerCluster.SetActive(hasTimer);
            if (_minTimerText != null)
                _minTimerText.gameObject.SetActive(hasTimer);
            if (_minStatePill != null)
                _minStatePill.gameObject.SetActive(false);
            if (_minStateText != null)
                _minStateText.gameObject.SetActive(false);
        }

        private static string ShortState(string state)
        {
            if (string.IsNullOrEmpty(state) || state == "Idle")
                return "";
            switch (state)
            {
                case "Running": return "LIVE";
                case "Warmup": return "WARMUP";
                case "Countdown": return "WARMUP";
                case "AwaitingScene": return "LOAD";
                case "Connecting": return "NET";
                case "Finished": return "DONE";
                case "Error": return "ERROR";
                case "FREE ROAM": return "ROAM";
                case "SPECTATE": return "SPEC";
                case "INSPECT": return "INSP";
                case "VIEW": return "VIEW";
                case "REPLAY": return "REPLAY";
                default:
                    return state.Length <= 8 ? state.ToUpperInvariant() : state.Substring(0, 8).ToUpperInvariant();
            }
        }

        private void ApplyRoam()
        {
            // Bottom room strip is permanently off (hold-Tab roster instead).
            if (_roamStrip != null && _roamStrip.activeSelf)
                _roamStrip.SetActive(false);
        }

        private void ApplyInspector()
        {
            if (_inspectorCard == null) return;
            bool visible = _valInspectorVisible && _valInspectorText.Length > 0;
            if (_inspectorCard.activeSelf != visible)
                _inspectorCard.SetActive(visible);
            SetText(_inspectorText, _valInspectorText);
        }

        private void ApplySpectate()
        {
            if (_spectateStrip == null) return;
            if (_spectateStrip.activeSelf != _valSpectateVisible)
                _spectateStrip.SetActive(_valSpectateVisible);
            SetText(_spectateStatusText, _valSpectateStatus);
            for (int i = 0; i < SpectateLegendSlots; i++)
            {
                Text slot = _spectateLegendTexts[i];
                if (slot == null) continue;
                string label = _valSpectateLegend != null && i < _valSpectateLegend.Length ? _valSpectateLegend[i] : "";
                SetText(slot, label);
                if (_valSpectateColors != null && i < _valSpectateColors.Length)
                    slot.color = _valSpectateColors[i];
            }
        }

        private void ReapplyValues()
        {
            SetText(_minTimerText, _valTimer);
            ApplyMinimalVisibility();
            ApplyCenter();
            ApplySpectate();
            if (_roamStrip != null)
                _roamStrip.SetActive(false);
            ApplyInspector();
        }

        private void ApplyCenter()
        {
            string v = _valCenter;
            bool big = v.Length > 0 && v.Length <= 3;
            SetText(_centerBigText, big ? v : "");
            SetText(_centerBannerText, big ? "" : v);
            if (!big && _centerBannerText != null && v.Length > 0)
                _centerBannerText.color = BannerColor(v);
        }

        private static int Round(float v) => Mathf.Max(6, Mathf.RoundToInt(v));

        private static RectTransform MakeRect(Transform parent, string name,
            Vector2 aMin, Vector2 aMax, Vector2 pivot, Vector2 pos, Vector2 size)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rect = go.AddComponent<RectTransform>();
            rect.anchorMin = aMin;
            rect.anchorMax = aMax;
            rect.pivot = pivot;
            rect.anchoredPosition = pos;
            rect.sizeDelta = size;
            return rect;
        }

        private static Image MakeImage(Transform parent, string name, Color color,
            Vector2 aMin, Vector2 aMax, Vector2 pivot, Vector2 pos, Vector2 size)
        {
            var rect = MakeRect(parent, name, aMin, aMax, pivot, pos, size);
            var image = rect.gameObject.AddComponent<Image>();
            image.color = color;
            image.raycastTarget = false;
            return image;
        }

        private static RectTransform MakePanel(Transform parent, string name, Color color,
            Vector2 aMin, Vector2 aMax, Vector2 pivot, Vector2 pos, Vector2 size)
            => (RectTransform)MakeImage(parent, name, color, aMin, aMax, pivot, pos, size).transform;

        private Text MakeText(Transform parent, string name, int fontSize, Color color,
            TextAnchor align, bool bold,
            Vector2 aMin, Vector2 aMax, Vector2 pivot, Vector2 pos, Vector2 size)
        {
            var rect = MakeRect(parent, name, aMin, aMax, pivot, pos, size);
            var text = rect.gameObject.AddComponent<Text>();
            text.font = _font;
            text.fontSize = fontSize;
            text.color = color;
            text.alignment = align;
            text.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.raycastTarget = false;
            text.text = "";
            var outline = rect.gameObject.AddComponent<Outline>();
            outline.effectColor = new Color(0f, 0f, 0f, 0.85f);
            outline.effectDistance = new Vector2(1.1f, -1.1f);
            return text;
        }

        private static void SetText(Text target, string value)
        {
            if (target == null) return;
            if (value == null) value = "";
            if (target.text != value) target.text = value;
        }

        private static void PlaceOnBar(RectTransform marker, float norm)
        {
            var a = new Vector2(0.5f, norm);
            marker.anchorMin = a;
            marker.anchorMax = a;
            marker.anchoredPosition = Vector2.zero;
        }

        private static float Normalize(float y)
            => Mathf.Clamp01((y - BarMinY) / (BarMaxY - BarMinY));

        private static Color StateColor(string state)
        {
            switch (state)
            {
                case "Running": return Success;
                case "Warmup": return Warn;
                case "Countdown": return AccentColor;
                case "Error": return Danger;
                case "Finished": return Success;
                case "FREE ROAM": return Success;
                case "REPLAY":
                case "SPECTATE":
                case "INSPECT": return AccentColor;
                default: return TextMain;
            }
        }

        private static Color BannerColor(string text)
        {
            if (text.StartsWith("VICTORY", StringComparison.Ordinal)
                || text.StartsWith("FINISH", StringComparison.Ordinal))
                return Success;
            if (text.StartsWith("DEFEAT", StringComparison.Ordinal))
                return Danger;
            return TextMain;
        }

        private static Color Rgba(int r, int g, int b, int a)
            => new Color(r / 255f, g / 255f, b / 255f, a / 255f);

        public static string FormatClock(TimeSpan t)
            => string.Format("{0:00}:{1:00}.{2:000}", (int)t.TotalMinutes, t.Seconds, t.Milliseconds);

        public static string FormatMs(long ms)
            => ms < 0 ? "--:--.---" : FormatClock(TimeSpan.FromMilliseconds(ms));
    }
}
