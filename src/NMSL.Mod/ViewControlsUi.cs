using System;
using System.Globalization;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace NMSL.Mod
{
    /// <summary>
    /// Clickable spectator transport bar + collapsible right options panel.
    /// Layout uses anchored bands + VerticalLayoutGroup — never stretch-to-parent
    /// labels with conflicting offsets (that stacked every row on top of each other).
    /// </summary>
    internal sealed class ViewControlsUi
    {
        private SpectateSession _session;
        private GameObject _root;
        private Canvas _canvas;
        private Slider _timeline;
        private Text _timeLabel;
        private Text _playLabel;
        private RectTransform _sidePanelRt;
        private GameObject _sideBody;
        private Text _arrowLabel;
        private Text _modeLabel;
        private Text _speedLabel;
        private Text _interpLabel;
        private GameObject _camProps;
        private Text _camLabel;
        private InputField _speedField;
        private bool _panelOpen = true;
        private bool _scrubbing;
        private bool _built;
        private Sprite _white;

        public bool Built { get { return _built && _root != null; } }

        public void Bind(SpectateSession session)
        {
            _session = session;
            if (!_built)
                Build();
            SetVisible(true);
            RefreshAll();
        }

        public void Unbind()
        {
            _session = null;
            SetVisible(false);
        }

        public void Tick()
        {
            if (_session == null || !_built)
                return;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;

            if (!_scrubbing && _timeline != null)
            {
                float dur = Mathf.Max(0.001f, _session.Duration);
                _timeline.SetValueWithoutNotify(Mathf.Clamp01(_session.Clock / dur));
            }
            RefreshLabels();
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
            _built = false;
            _session = null;
        }

        private void SetVisible(bool on)
        {
            if (_root != null && _root.activeSelf != on)
                _root.SetActive(on);
        }

        private void Build()
        {
            try
            {
                EnsureEventSystem();
                var tex = Texture2D.whiteTexture;
                _white = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height),
                    new Vector2(0.5f, 0.5f), 100f);

                _root = new GameObject("NMSL.ViewControls");
                UnityEngine.Object.DontDestroyOnLoad(_root);
                _canvas = _root.AddComponent<Canvas>();
                _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                _canvas.sortingOrder = 5000;
                var scaler = _root.AddComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(1920, 1080);
                scaler.matchWidthOrHeight = 0.5f;
                _root.AddComponent<GraphicRaycaster>();

                BuildTransport();
                BuildSidePanel();
                _built = true;
            }
            catch (Exception ex)
            {
                NmslPlugin.Log.LogError("ViewControlsUi build failed: " + ex);
                _built = false;
            }
        }

        private static void EnsureEventSystem()
        {
            if (UnityEngine.Object.FindObjectOfType<EventSystem>() != null)
                return;
            var go = new GameObject("NMSL.EventSystem");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.AddComponent<EventSystem>();
            go.AddComponent<StandaloneInputModule>();
        }

        private void BuildTransport()
        {
            // Manual bottom-up layout (no LayoutGroup sizing traps).
            // Previous bug: LayoutElement-only buttons kept Unity's default 100×100
            // sizeDelta, so "14px" buttons were actually huge and covered the slider.
            //
            // Units are CanvasScaler reference pixels (1920×1080). Bottom margin keeps
            // the bar off the screen edge; gap is measured from the bottom of the
            // button row to the top of the slider.
            const float barW = 340f;
            const float btn = 18f;
            const float play = 20f;
            const float slideH = 16f;
            const float gap = 8f;          // button-bottom → slider-top
            const float padX = 10f;
            const float padTop = 6f;
            const float padBot = 6f;
            const float screenMargin = 28f; // bar bottom → screen bottom
            const float btnSpacing = 4f;
            float barH = padTop + play + gap + slideH + padBot;

            var bar = MakePanel(_root.transform, "Transport",
                new Color(0.08f, 0.10f, 0.14f, 0.90f),
                anchorMin: new Vector2(0.5f, 0f),
                anchorMax: new Vector2(0.5f, 0f),
                pivot: new Vector2(0.5f, 0f),
                anchoredPos: new Vector2(0f, screenMargin),
                size: new Vector2(barW, barH));

            // --- Slider row: bottom of bar (explicit anchors, no layout group) ---
            var slideGo = new GameObject("SlideRow");
            slideGo.transform.SetParent(bar, false);
            var slideRt = slideGo.GetComponent<RectTransform>() ?? slideGo.AddComponent<RectTransform>();
            slideRt.anchorMin = new Vector2(0f, 0f);
            slideRt.anchorMax = new Vector2(1f, 0f);
            slideRt.pivot = new Vector2(0.5f, 0f);
            slideRt.anchoredPosition = new Vector2(0f, padBot);
            slideRt.sizeDelta = new Vector2(-(padX * 2f), slideH);

            _timeline = MakeSlider(slideGo.transform, "Timeline",
                new Vector2(0f, 0.15f), new Vector2(0.70f, 0.85f));
            _timeline.onValueChanged.AddListener(OnTimelineChanged);
            var trigger = _timeline.gameObject.AddComponent<EventTrigger>();
            AddTrigger(trigger, EventTriggerType.PointerDown, () => { _scrubbing = true; });
            AddTrigger(trigger, EventTriggerType.PointerUp, () =>
            {
                _scrubbing = false;
                ApplyTimelineSeek();
            });

            _timeLabel = MakeLabel(slideGo.transform, "Time", 11, new Color(0.91f, 0.93f, 0.95f),
                TextAnchor.MiddleRight,
                new Vector2(0.72f, 0f), new Vector2(1f, 1f),
                new Vector2(2f, 0f), new Vector2(0f, 0f));
            _timeLabel.text = "0:00 / 0:00";

            // --- Button row: bottom edge sits gap px above slider top ---
            // slider top Y = padBot + slideH; button bottom Y = that + gap
            float btnBottomY = padBot + slideH + gap;
            var btnRow = new GameObject("Btns");
            btnRow.transform.SetParent(bar, false);
            var btnRt = btnRow.GetComponent<RectTransform>() ?? btnRow.AddComponent<RectTransform>();
            btnRt.anchorMin = new Vector2(0.5f, 0f);
            btnRt.anchorMax = new Vector2(0.5f, 0f);
            btnRt.pivot = new Vector2(0.5f, 0f); // position = bottom of the row
            btnRt.anchoredPosition = new Vector2(0f, btnBottomY);
            // Width fits the 7 buttons; height = tallest (play). Grows UP from pivot.
            float rowW = btn * 6f + play + btnSpacing * 6f;
            btnRt.sizeDelta = new Vector2(rowW, play);

            var hlg = btnRow.AddComponent<HorizontalLayoutGroup>();
            hlg.childAlignment = TextAnchor.MiddleCenter;
            hlg.spacing = btnSpacing;
            hlg.padding = new RectOffset(0, 0, 0, 0);
            // Drive child sizes from LayoutElement + sizeDelta we set below.
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = false;

            MakeTextBtn(btnRow.transform, "<<<", () => Seek(-10f), btn);
            MakeTextBtn(btnRow.transform, "<<", () => Seek(-5f), btn);
            MakeTextBtn(btnRow.transform, "<", () => Seek(-1f), btn);
            _playLabel = MakeTextBtn(btnRow.transform, "||", () =>
            {
                if (_session != null) _session.TogglePause();
                RefreshPlayIcon();
            }, play);
            MakeTextBtn(btnRow.transform, ">", () => Seek(1f), btn);
            MakeTextBtn(btnRow.transform, ">>", () => Seek(5f), btn);
            MakeTextBtn(btnRow.transform, ">>>", () => Seek(10f), btn);
        }

        private void BuildSidePanel()
        {
            // Right-middle docked panel
            _sidePanelRt = MakePanel(_root.transform, "Side",
                new Color(0.10f, 0.12f, 0.16f, 0.95f),
                anchorMin: new Vector2(1f, 0.5f),
                anchorMax: new Vector2(1f, 0.5f),
                pivot: new Vector2(1f, 0.5f),
                anchoredPos: new Vector2(-12f, 0f),
                size: new Vector2(250f, 380f));

            // Collapse tab on the left edge (outside panel content)
            var arrowGo = MakeButton(_sidePanelRt, "Arrow", "›", () => TogglePanel(),
                size: new Vector2(24f, 56f));
            var art = arrowGo.GetComponent<RectTransform>();
            art.anchorMin = new Vector2(0f, 0.5f);
            art.anchorMax = new Vector2(0f, 0.5f);
            art.pivot = new Vector2(1f, 0.5f);
            art.anchoredPosition = new Vector2(0f, 0f);
            _arrowLabel = arrowGo.GetComponentInChildren<Text>();
            if (_arrowLabel != null)
                _arrowLabel.fontSize = 22;

            // Body fills panel with padding; VerticalLayoutGroup stacks rows cleanly
            _sideBody = new GameObject("Body");
            _sideBody.transform.SetParent(_sidePanelRt, false);
            var bodyRt = _sideBody.AddComponent<RectTransform>();
            bodyRt.anchorMin = Vector2.zero;
            bodyRt.anchorMax = Vector2.one;
            bodyRt.offsetMin = new Vector2(14f, 14f);
            bodyRt.offsetMax = new Vector2(-14f, -14f);

            var vlg = _sideBody.AddComponent<VerticalLayoutGroup>();
            vlg.childAlignment = TextAnchor.UpperLeft;
            vlg.spacing = 6f;
            vlg.padding = new RectOffset(0, 0, 0, 0);
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            AddSectionLabel(bodyRt, "VIEW MODE");
            _modeLabel = AddValueLabel(bodyRt, "WATCH");
            AddButtonRow(bodyRt, "◀", "▶", () => CycleMode(-1), () => CycleMode(1));

            AddSpacer(bodyRt, 8f);
            AddSectionLabel(bodyRt, "SPEED");
            _speedLabel = AddValueLabel(bodyRt, "1x");
            AddButtonRow(bodyRt, "◀", "▶", () => NudgeSpeed(-0.1f), () => NudgeSpeed(0.1f));
            _speedField = AddInputRow(bodyRt, "1");
            _speedField.onEndEdit.AddListener(OnSpeedTyped);

            AddSpacer(bodyRt, 8f);
            AddSectionLabel(bodyRt, "INTERPOLATION");
            _interpLabel = AddValueLabel(bodyRt, "ENABLED");
            AddButtonRow(bodyRt, "ON", "OFF",
                () => { if (_session != null) _session.SetInterpolate(true); RefreshAll(); },
                () => { if (_session != null) _session.SetInterpolate(false); RefreshAll(); });

            AddSpacer(bodyRt, 8f);
            _camProps = new GameObject("CamBlock");
            _camProps.transform.SetParent(bodyRt, false);
            var camBlockRt = _camProps.AddComponent<RectTransform>();
            var camLe = _camProps.AddComponent<LayoutElement>();
            camLe.minHeight = 72f;
            camLe.preferredHeight = 72f;
            var camV = _camProps.AddComponent<VerticalLayoutGroup>();
            camV.spacing = 4f;
            camV.childControlWidth = true;
            camV.childControlHeight = true;
            camV.childForceExpandWidth = true;
            camV.childForceExpandHeight = false;
            AddSectionLabel(camBlockRt, "CAMERA");
            _camLabel = AddValueLabel(camBlockRt, "SMOOTH");
            var tog = MakeLayoutButton(camBlockRt, "TOGGLE", () =>
            {
                if (_session != null)
                    _session.ToggleWatchCameraMode();
                RefreshAll();
            }, 32f);
        }

        private void TogglePanel()
        {
            _panelOpen = !_panelOpen;
            if (_sideBody != null)
                _sideBody.SetActive(_panelOpen);
            if (_arrowLabel != null)
                _arrowLabel.text = _panelOpen ? "›" : "‹";
            if (_sidePanelRt != null)
                _sidePanelRt.sizeDelta = new Vector2(_panelOpen ? 250f : 28f, _panelOpen ? 380f : 56f);
        }

        private void Seek(float delta)
        {
            if (_session != null)
                _session.SeekDelta(delta);
        }

        private void CycleMode(int dir)
        {
            if (_session == null) return;
            int m = ((int)_session.Mode + dir + 3) % 3;
            _session.SetViewMode((SpectateSession.ViewMode)m);
            RefreshAll();
        }

        private void NudgeSpeed(float d)
        {
            if (_session == null) return;
            _session.SetSpeed(_session.Speed + d);
            RefreshAll();
        }

        private void OnSpeedTyped(string s)
        {
            if (_session == null) return;
            float v;
            if (float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v))
                _session.SetSpeed(v);
            else if (s != null && s.EndsWith("x", StringComparison.OrdinalIgnoreCase)
                     && float.TryParse(s.Substring(0, s.Length - 1), NumberStyles.Float,
                         CultureInfo.InvariantCulture, out v))
                _session.SetSpeed(v);
            RefreshAll();
        }

        private void OnTimelineChanged(float v)
        {
            if (!_scrubbing || _session == null)
                return;
            _session.SeekTo(v * Mathf.Max(0.001f, _session.Duration));
        }

        private void ApplyTimelineSeek()
        {
            if (_session == null || _timeline == null)
                return;
            _session.SeekTo(_timeline.value * Mathf.Max(0.001f, _session.Duration));
        }

        private void RefreshPlayIcon()
        {
            if (_playLabel == null || _session == null)
                return;
            // Text glyphs stay sharp under CanvasScaler (no procedural bitmaps).
            _playLabel.text = _session.Paused ? ">" : "||";
        }

        private void RefreshLabels()
        {
            if (_session == null)
                return;
            if (_timeLabel != null)
            {
                _timeLabel.text = HudOverlay.FormatClock(TimeSpan.FromSeconds(_session.Clock))
                    + " / " + HudOverlay.FormatClock(TimeSpan.FromSeconds(_session.Duration));
            }
            RefreshPlayIcon();
        }

        private void RefreshAll()
        {
            if (_session == null)
                return;
            if (_modeLabel != null)
                _modeLabel.text = _session.Mode.ToString().ToUpperInvariant();
            if (_speedLabel != null)
                _speedLabel.text = _session.Speed.ToString("0.##", CultureInfo.InvariantCulture) + "x";
            if (_speedField != null && !_speedField.isFocused)
                _speedField.text = _session.Speed.ToString("0.##", CultureInfo.InvariantCulture);
            if (_camProps != null)
                _camProps.SetActive(_session.Mode == SpectateSession.ViewMode.Watch);
            if (_camLabel != null)
                _camLabel.text = _session.WatchCamera == SpectateSession.WatchCameraMode.Lock
                    ? "LOCK" : "SMOOTH";
            if (_interpLabel != null)
                _interpLabel.text = _session.Interpolate ? "ENABLED" : "DISABLED";
            RefreshLabels();
        }

        // ---------- layout helpers ----------

        private static RectTransform MakePanel(Transform parent, string name, Color bg,
            Vector2 anchorMin, Vector2 anchorMax, Vector2 pivot, Vector2 anchoredPos, Vector2 size)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.pivot = pivot;
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = size;
            var img = go.AddComponent<Image>();
            img.color = bg;
            img.raycastTarget = true;
            return rt;
        }

        private static RectTransform MakeChild(Transform parent, string name,
            Vector2 aMin, Vector2 aMax, Vector2 offMin, Vector2 offMax)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchorMin = aMin;
            rt.anchorMax = aMax;
            rt.offsetMin = offMin;
            rt.offsetMax = offMax;
            return rt;
        }

        private Text AddSectionLabel(Transform parent, string text)
        {
            var t = MakeLayoutLabel(parent, text, 12, new Color(0.55f, 0.58f, 0.65f), 18f);
            t.fontStyle = FontStyle.Bold;
            return t;
        }

        private Text AddValueLabel(Transform parent, string text)
        {
            return MakeLayoutLabel(parent, text, 16, Color.white, 24f);
        }

        private static Text MakeLayoutLabel(Transform parent, string text, int size, Color c, float height)
        {
            var go = new GameObject("L");
            go.transform.SetParent(parent, false);
            var le = go.AddComponent<LayoutElement>();
            le.minHeight = height;
            le.preferredHeight = height;
            var t = go.AddComponent<Text>();
            t.font = ResolveFont();
            t.fontSize = size;
            t.color = c;
            t.alignment = TextAnchor.MiddleLeft;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            t.verticalOverflow = VerticalWrapMode.Truncate;
            t.raycastTarget = false;
            t.text = text;
            var rt = go.GetComponent<RectTransform>();
            if (rt == null) rt = go.AddComponent<RectTransform>();
            return t;
        }

        private void AddSpacer(Transform parent, float h)
        {
            var go = new GameObject("Sp");
            go.transform.SetParent(parent, false);
            var le = go.AddComponent<LayoutElement>();
            le.minHeight = h;
            le.preferredHeight = h;
        }

        private void AddButtonRow(Transform parent, string a, string b, Action onA, Action onB)
        {
            var row = new GameObject("Row");
            row.transform.SetParent(parent, false);
            var le = row.AddComponent<LayoutElement>();
            le.minHeight = 28f;
            le.preferredHeight = 28f;
            var h = row.AddComponent<HorizontalLayoutGroup>();
            h.spacing = 6f;
            h.childAlignment = TextAnchor.MiddleLeft;
            h.childControlWidth = false;
            h.childControlHeight = true;
            h.childForceExpandWidth = false;
            h.childForceExpandHeight = true;
            MakeLayoutButton(row.transform, a, onA, 28f, 42f);
            MakeLayoutButton(row.transform, b, onB, 28f, 42f);
        }

        private InputField AddInputRow(Transform parent, string initial)
        {
            var go = new GameObject("Input");
            go.transform.SetParent(parent, false);
            var le = go.AddComponent<LayoutElement>();
            le.minHeight = 32f;
            le.preferredHeight = 32f;
            var img = go.AddComponent<Image>();
            img.color = new Color(0.12f, 0.14f, 0.18f, 1f);
            var field = go.AddComponent<InputField>();
            var textGo = new GameObject("Text");
            textGo.transform.SetParent(go.transform, false);
            var tr = textGo.AddComponent<RectTransform>();
            tr.anchorMin = Vector2.zero;
            tr.anchorMax = Vector2.one;
            tr.offsetMin = new Vector2(8f, 2f);
            tr.offsetMax = new Vector2(-8f, -2f);
            var t = textGo.AddComponent<Text>();
            t.font = ResolveFont();
            t.fontSize = 15;
            t.color = Color.white;
            t.alignment = TextAnchor.MiddleLeft;
            t.supportRichText = false;
            field.textComponent = t;
            field.text = initial;
            field.contentType = InputField.ContentType.Standard;
            return field;
        }

        private GameObject MakeLayoutButton(Transform parent, string label, Action onClick,
            float height, float width = 0f)
        {
            var go = new GameObject("Btn");
            go.transform.SetParent(parent, false);
            var le = go.AddComponent<LayoutElement>();
            le.minHeight = height;
            le.preferredHeight = height;
            if (width > 0f)
            {
                le.minWidth = width;
                le.preferredWidth = width;
            }
            else
            {
                le.flexibleWidth = 1f;
            }
            var img = go.AddComponent<Image>();
            img.color = new Color(0.18f, 0.22f, 0.28f, 1f);
            var btn = go.AddComponent<Button>();
            btn.targetGraphic = img;
            btn.onClick.AddListener(() => onClick());
            var textGo = new GameObject("T");
            textGo.transform.SetParent(go.transform, false);
            var tr = textGo.AddComponent<RectTransform>();
            tr.anchorMin = Vector2.zero;
            tr.anchorMax = Vector2.one;
            tr.offsetMin = Vector2.zero;
            tr.offsetMax = Vector2.zero;
            var t = textGo.AddComponent<Text>();
            t.font = ResolveFont();
            t.fontSize = 12;
            t.color = Color.white;
            t.alignment = TextAnchor.MiddleCenter;
            t.raycastTarget = false;
            t.text = label;
            return go;
        }

        /// <summary>
        /// Compact transport button with an explicit sizeDelta (required — Unity
        /// defaults new UI rects to 100×100, which LayoutElement alone does not override).
        /// Uses Text labels so glyphs stay sharp under CanvasScaler.
        /// </summary>
        private Text MakeTextBtn(Transform parent, string label, Action onClick, float size)
        {
            var go = new GameObject("TBtn");
            go.transform.SetParent(parent, false);
            var rt = go.GetComponent<RectTransform>() ?? go.AddComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(size, size);

            var le = go.AddComponent<LayoutElement>();
            le.preferredWidth = size;
            le.preferredHeight = size;
            le.minWidth = size;
            le.minHeight = size;
            le.flexibleWidth = 0f;
            le.flexibleHeight = 0f;

            var img = go.AddComponent<Image>();
            img.sprite = _white;
            img.color = new Color(0.18f, 0.22f, 0.28f, 1f);
            var btn = go.AddComponent<Button>();
            btn.targetGraphic = img;
            btn.onClick.AddListener(() => onClick());

            var textGo = new GameObject("T");
            textGo.transform.SetParent(go.transform, false);
            var tr = textGo.AddComponent<RectTransform>();
            tr.anchorMin = Vector2.zero;
            tr.anchorMax = Vector2.one;
            tr.offsetMin = Vector2.zero;
            tr.offsetMax = Vector2.zero;
            var t = textGo.AddComponent<Text>();
            t.font = ResolveFont();
            t.fontSize = size <= 18f ? 10 : 11;
            t.fontStyle = FontStyle.Bold;
            t.color = Color.white;
            t.alignment = TextAnchor.MiddleCenter;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.raycastTarget = false;
            t.text = label;
            return t;
        }

        private GameObject MakeButton(Transform parent, string name, string label, Action onClick, Vector2 size)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.sizeDelta = size;
            var img = go.AddComponent<Image>();
            img.color = new Color(0.18f, 0.22f, 0.28f, 1f);
            var btn = go.AddComponent<Button>();
            btn.targetGraphic = img;
            btn.onClick.AddListener(() => onClick());
            var textGo = new GameObject("T");
            textGo.transform.SetParent(go.transform, false);
            var tr = textGo.AddComponent<RectTransform>();
            tr.anchorMin = Vector2.zero;
            tr.anchorMax = Vector2.one;
            tr.offsetMin = Vector2.zero;
            tr.offsetMax = Vector2.zero;
            var t = textGo.AddComponent<Text>();
            t.font = ResolveFont();
            t.fontSize = 14;
            t.color = Color.white;
            t.alignment = TextAnchor.MiddleCenter;
            t.text = label;
            return go;
        }

        private static Text MakeLabel(Transform parent, string name, int size, Color c, TextAnchor align,
            Vector2 aMin, Vector2 aMax, Vector2 offMin, Vector2 offMax)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchorMin = aMin;
            rt.anchorMax = aMax;
            rt.offsetMin = offMin;
            rt.offsetMax = offMax;
            var t = go.AddComponent<Text>();
            t.font = ResolveFont();
            t.fontSize = size;
            t.color = c;
            t.alignment = align;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.raycastTarget = false;
            return t;
        }

        private static Slider MakeSlider(Transform parent, string name, Vector2 aMin, Vector2 aMax)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchorMin = aMin;
            rt.anchorMax = aMax;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            var bg = new GameObject("Bg");
            bg.transform.SetParent(go.transform, false);
            var bgr = bg.AddComponent<RectTransform>();
            bgr.anchorMin = new Vector2(0f, 0.3f);
            bgr.anchorMax = new Vector2(1f, 0.7f);
            bgr.offsetMin = Vector2.zero;
            bgr.offsetMax = Vector2.zero;
            var bgi = bg.AddComponent<Image>();
            bgi.color = new Color(0.2f, 0.24f, 0.3f, 1f);

            var fillArea = new GameObject("Fill Area");
            fillArea.transform.SetParent(go.transform, false);
            var far = fillArea.AddComponent<RectTransform>();
            far.anchorMin = new Vector2(0f, 0.3f);
            far.anchorMax = new Vector2(1f, 0.7f);
            far.offsetMin = Vector2.zero;
            far.offsetMax = Vector2.zero;
            var fill = new GameObject("Fill");
            fill.transform.SetParent(fillArea.transform, false);
            var fr = fill.AddComponent<RectTransform>();
            fr.anchorMin = Vector2.zero;
            fr.anchorMax = Vector2.one;
            fr.offsetMin = Vector2.zero;
            fr.offsetMax = Vector2.zero;
            var fi = fill.AddComponent<Image>();
            fi.color = new Color(1f, 0.33f, 0f, 1f);

            var handleArea = new GameObject("Handle Slide Area");
            handleArea.transform.SetParent(go.transform, false);
            var har = handleArea.AddComponent<RectTransform>();
            har.anchorMin = Vector2.zero;
            har.anchorMax = Vector2.one;
            har.offsetMin = new Vector2(8f, 0f);
            har.offsetMax = new Vector2(-8f, 0f);
            var handle = new GameObject("Handle");
            handle.transform.SetParent(handleArea.transform, false);
            var hr = handle.AddComponent<RectTransform>();
            hr.sizeDelta = new Vector2(18f, 18f);
            var hi = handle.AddComponent<Image>();
            hi.color = Color.white;

            var slider = go.AddComponent<Slider>();
            slider.fillRect = fr;
            slider.handleRect = hr;
            slider.targetGraphic = hi;
            slider.direction = Slider.Direction.LeftToRight;
            slider.minValue = 0f;
            slider.maxValue = 1f;
            return slider;
        }

        private static Font ResolveFont()
        {
            Font f = Resources.GetBuiltinResource<Font>("Arial.ttf");
            if (f == null)
                f = Font.CreateDynamicFontFromOSFont(new[] { "Segoe UI", "Arial", "Helvetica" }, 14);
            return f;
        }

        private static void AddTrigger(EventTrigger trigger, EventTriggerType type, Action action)
        {
            var entry = new EventTrigger.Entry { eventID = type };
            entry.callback.AddListener(_ => action());
            trigger.triggers.Add(entry);
        }
    }
}
