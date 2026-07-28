using System;
using System.Reflection;
using System.Text;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace NMSL.Mod
{
    /// <summary>
    /// Auto-starts the game from the title menu while a session (Duel, Speedrun,
    /// or Practice - including offline replay playback) is waiting for scene
    /// "Mian", so the player never has to click the menu.
    ///
    /// Primary path (recon, Loader IL dumps): the title scene "Loader" hosts the
    /// Loader MonoBehaviour. Loader.StartGame() wipes SaveGame0/1 then starts the
    /// fade into "Mian" — always a fresh New Game, never Continue (so mid-mountain
    /// saves cannot leak into competitive sessions). Guards loadFinished/safeToClick
    /// via AccessTools so we only invoke when the menu is clickable.
    ///
    /// Fallback (Loader missing/changed at runtime): scan active
    /// UnityEngine.UI.Button components, log the full button list once, and
    /// click the one whose label matches new game/start/play (continue is last resort).
    /// </summary>
    internal sealed class MenuAutoStarter
    {
        private const float AttemptIntervalSec = 1f;
        private const float ReinvokeIntervalSec = 10f; // fade+activation takes a while; don't stack coroutines
        private const float ButtonListLogIntervalSec = 10f;

        /// <summary>Prefer New Game; Continue only if nothing else matches.</summary>
        private static readonly string[] LabelMatches = { "new game", "start", "play", "continue" };

        private readonly ManualLogSource _log;

        private FieldInfo _loadFinishedField;
        private FieldInfo _safeToClickField;
        private FieldInfo _canContinueField;
        private bool _fieldsResolved;
        private bool _loaderPathBroken;

        private float _nextAttemptTime;
        private float _nextInvokeAllowedTime;
        private float _nextButtonListLogTime;
        private float _nextNotReadyLogTime;
        private bool _buttonsLoggedOnce;

        public MenuAutoStarter(ManualLogSource log)
        {
            _log = log;
        }

        /// <summary>Call when a new session arrives so the next wait starts fresh.</summary>
        public void Reset()
        {
            _nextAttemptTime = 0f;
            _nextInvokeAllowedTime = 0f;
            _nextButtonListLogTime = 0f;
            _nextNotReadyLogTime = 0f;
            _buttonsLoggedOnce = false;
        }

        /// <summary>
        /// Call every Update. Only acts while <paramref name="sessionWaiting"/>
        /// (any session in AwaitingScene) and NEVER while the mountain scene is
        /// active.
        /// </summary>
        public void Tick(float now, bool sessionWaiting, bool inGameScene)
        {
            try
            {
                if (!sessionWaiting || inGameScene)
                    return;
                if (now < _nextAttemptTime)
                    return;
                _nextAttemptTime = now + AttemptIntervalSec;

                if (!_loaderPathBroken && TryLoaderDirect(now))
                    return;
                TryButtonFallback(now);
            }
            catch (Exception ex)
            {
                _log.LogError("menu auto-start tick failed: " + ex);
            }
        }

        // ---------- primary: direct Loader.StartGame() (New Game) ----------

        private bool TryLoaderDirect(float now)
        {
            try
            {
                Loader loader = UnityEngine.Object.FindObjectOfType<Loader>();
                if (loader == null)
                    return false; // not on the title menu (settings sub-scene etc.) -> fallback scan

                if (!_fieldsResolved)
                {
                    _fieldsResolved = true;
                    _loadFinishedField = AccessTools.Field(typeof(Loader), "loadFinished");
                    _safeToClickField = AccessTools.Field(typeof(Loader), "safeToClick");
                    _canContinueField = AccessTools.Field(typeof(Loader), "canContinue");
                    if (_loadFinishedField == null || _safeToClickField == null)
                        _log.LogWarning("menu auto-start: Loader guard fields not found; will invoke StartGame blind.");
                }

                bool loadFinished = _loadFinishedField == null || (bool)_loadFinishedField.GetValue(loader);
                bool safeToClick = _safeToClickField == null || (bool)_safeToClickField.GetValue(loader);
                if (!loadFinished || !safeToClick)
                {
                    if (now >= _nextNotReadyLogTime)
                    {
                        _nextNotReadyLogTime = now + ButtonListLogIntervalSec;
                        _log.LogInfo("menu auto-start: Loader found but not clickable yet (loadFinished="
                            + loadFinished + ", safeToClick=" + safeToClick + "); retrying every 1 s.");
                    }
                    return true; // Loader owns the menu; no button fallback needed
                }

                if (now < _nextInvokeAllowedTime)
                    return true; // StartGame already invoked; Mian fade/activation in flight

                // StartGame wipes SaveGame0/1 then starts — never resume a mid-mountain save.
                loader.StartGame();
                _nextInvokeAllowedTime = now + ReinvokeIntervalSec;
                _log.LogInfo("menu auto-start: invoked Loader.StartGame() (fresh New Game, no continue); "
                    + "scene 'Mian' should activate after the menu fade.");
                return true;
            }
            catch (Exception ex)
            {
                _loaderPathBroken = true;
                _log.LogError("menu auto-start: Loader direct path failed, using button fallback from now on: " + ex);
                return false;
            }
        }

        // ---------- fallback: scan uGUI buttons by label ----------

        private void TryButtonFallback(float now)
        {
            Button[] buttons = UnityEngine.Object.FindObjectsOfType<Button>();

            if (!_buttonsLoggedOnce || now >= _nextButtonListLogTime)
            {
                _buttonsLoggedOnce = true;
                _nextButtonListLogTime = now + ButtonListLogIntervalSec;
                var sb = new StringBuilder("menu auto-start: active buttons (");
                sb.Append(buttons.Length).Append("): ");
                for (int i = 0; i < buttons.Length; i++)
                {
                    if (i > 0)
                        sb.Append(", ");
                    sb.Append(buttons[i].gameObject.name).Append("='").Append(GetButtonLabel(buttons[i])).Append("'");
                }
                _log.LogInfo(sb.ToString());
            }

            Button best = null;
            string bestLabel = null;
            int bestRank = int.MaxValue;
            for (int i = 0; i < buttons.Length; i++)
            {
                Button b = buttons[i];
                if (b == null || !b.isActiveAndEnabled || !b.interactable)
                    continue;
                string label = GetButtonLabel(b);
                if (string.IsNullOrEmpty(label))
                    continue;
                string norm = label.Trim().ToLowerInvariant();
                for (int r = 0; r < LabelMatches.Length; r++)
                {
                    if (norm == LabelMatches[r] && r < bestRank)
                    {
                        best = b;
                        bestLabel = label.Trim();
                        bestRank = r; // "new game" preferred over "continue"
                    }
                }
            }

            if (best == null)
                return; // keep logging the list every 10 s, do nothing harmful

            if (now < _nextInvokeAllowedTime)
                return;
            _nextInvokeAllowedTime = now + ReinvokeIntervalSec;
            _log.LogInfo("menu auto-start: clicking button '" + best.gameObject.name
                + "' (label '" + bestLabel + "') via onClick.Invoke().");
            best.onClick.Invoke();
        }

        /// <summary>
        /// Best-effort button label: uGUI Text child first, then any TextMeshPro
        /// component's "text" property via reflection (the title menu uses TMP,
        /// which this project deliberately does not reference).
        /// </summary>
        private static string GetButtonLabel(Button button)
        {
            try
            {
                Text text = button.GetComponentInChildren<Text>(true);
                if (text != null && !string.IsNullOrEmpty(text.text))
                    return text.text;

                Component[] children = button.GetComponentsInChildren<Component>(true);
                for (int i = 0; i < children.Length; i++)
                {
                    Component c = children[i];
                    if (c == null)
                        continue;
                    Type type = c.GetType();
                    if (type.Name.IndexOf("TextMeshPro", StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    PropertyInfo prop = AccessTools.Property(type, "text");
                    if (prop == null)
                        continue;
                    string value = prop.GetValue(c, null) as string;
                    if (!string.IsNullOrEmpty(value))
                        return value;
                }
            }
            catch
            {
                // label extraction is diagnostics only; never let it throw
            }
            return "";
        }
    }
}
