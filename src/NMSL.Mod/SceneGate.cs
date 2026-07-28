using System;
using BepInEx.Logging;
using UnityEngine.SceneManagement;

namespace NMSL.Mod
{
    /// <summary>
    /// Tracks whether the mountain scene ("Mian" - the game's famous typo) is
    /// active and raises a ready event two frames after it loads (the delay the
    /// existing MP mod uses before touching scene objects, GameRecon.md (a)).
    /// IsInGame is polled from Tick rather than derived from events, so it is
    /// immune to Unity's load-before-unload event ordering on Mian -> Mian
    /// restarts.
    /// </summary>
    internal sealed class SceneGate
    {
        public const string GameSceneName = "Mian";
        private const int ReadyFrameDelay = 2;

        private readonly ManualLogSource _log;
        private int _framesUntilReady = -1; // -1 = no pending wait
        private bool _attached;

        public SceneGate(ManualLogSource log)
        {
            _log = log;
        }

        /// <summary>Active scene is the mountain. Refreshed every Tick.</summary>
        public bool IsInGame { get; private set; }

        /// <summary>Fired on the main thread 2 frames after "Mian" finished loading.</summary>
        public event Action GameSceneReady;

        /// <summary>Fired when a "Mian" instance is unloaded. Also fires on restart reloads.</summary>
        public event Action GameSceneUnloaded;

        public void Attach()
        {
            if (_attached)
                return;
            _attached = true;
            SceneManager.sceneLoaded += OnSceneLoaded;
            SceneManager.sceneUnloaded += OnSceneUnloaded;
            // The plugin normally comes alive in the "Loader" menu scene, but if
            // it ever starts with the mountain already open, treat it as loaded.
            Scene active = SceneManager.GetActiveScene();
            if (active.IsValid() && active.isLoaded && active.name == GameSceneName)
            {
                IsInGame = true;
                _framesUntilReady = ReadyFrameDelay;
            }
        }

        public void Detach()
        {
            if (!_attached)
                return;
            _attached = false;
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
        }

        /// <summary>Call once per Update from the main thread.</summary>
        public void Tick()
        {
            try
            {
                Scene active = SceneManager.GetActiveScene();
                IsInGame = active.IsValid() && active.name == GameSceneName;
                if (_framesUntilReady > 0)
                {
                    _framesUntilReady--;
                }
                else if (_framesUntilReady == 0)
                {
                    _framesUntilReady = -1;
                    if (IsInGame)
                        Raise(GameSceneReady, "GameSceneReady");
                }
            }
            catch (Exception ex)
            {
                _log.LogError("SceneGate tick failed: " + ex);
            }
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            try
            {
                if (scene.name != GameSceneName)
                    return;
                _framesUntilReady = ReadyFrameDelay;
                _log.LogInfo("Scene '" + GameSceneName + "' loaded; acquiring player refs in "
                    + ReadyFrameDelay + " frames.");
            }
            catch (Exception ex)
            {
                _log.LogError("sceneLoaded handler failed: " + ex);
            }
        }

        private void OnSceneUnloaded(Scene scene)
        {
            try
            {
                if (scene.name != GameSceneName)
                    return;
                // On a restart (Mian -> Mian) Unity loads the new instance before
                // unloading the old one; refs into the old scene die either way,
                // so subscribers must always clear their cached objects here.
                Raise(GameSceneUnloaded, "GameSceneUnloaded");
            }
            catch (Exception ex)
            {
                _log.LogError("sceneUnloaded handler failed: " + ex);
            }
        }

        private void Raise(Action evt, string name)
        {
            if (evt == null)
                return;
            try
            {
                evt();
            }
            catch (Exception ex)
            {
                _log.LogError(name + " handler failed: " + ex);
            }
        }
    }
}
