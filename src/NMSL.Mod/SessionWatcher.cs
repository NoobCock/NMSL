using System;
using System.IO;
using BepInEx.Logging;
using NMSL.Shared.Session;

namespace NMSL.Mod
{
    /// <summary>
    /// Polls for a session handshake file every 2 s. Locations (game-local first):
    /// <c>&lt;GameRoot&gt;\NMSLBattlefield\session.ini</c> (pure-inject path),
    /// then %APPDATA% (may be invisible to the game on some installs).
    /// Never uses BepInEx.Paths / plugins folder.
    /// </summary>
    internal sealed class SessionWatcher
    {
        private const float PollIntervalSec = 2f;

        private readonly ManualLogSource _log;
        private readonly string[] _candidates;
        private float _nextPollTime;
        private float _nextHeartbeatTime;
        private int _pollCount;
        private long _lastConsumedMs;
        private long _lastRaisedMs;

        public event Action<SessionInfo> NewSession;

        public SessionWatcher(ManualLogSource log)
        {
            _log = log;
            _candidates = new[] { GamePaths.SessionIni, SessionFile.DefaultPath };
            _log.LogInfo("session watcher paths: " + string.Join(" | ", _candidates));
        }

        public void Poll(float now)
        {
            if (now < _nextPollTime)
                return;
            _nextPollTime = now + PollIntervalSec;
            _pollCount++;
            if (now >= _nextHeartbeatTime)
            {
                _nextHeartbeatTime = now + 60f;
                try
                {
                    _log.LogInfo("watcher heartbeat: polls=" + _pollCount
                        + " gameLocal=" + File.Exists(_candidates[0])
                        + " appData=" + File.Exists(_candidates[1])
                        + " time=" + DateTime.Now.ToString("HH:mm:ss"));
                }
                catch (Exception ex)
                {
                    _log.LogWarning("watcher heartbeat failed: " + ex.Message);
                }
            }
            try
            {
                SessionInfo info = null;
                string source = null;
                foreach (string path in _candidates)
                {
                    SessionInfo candidate = SessionFile.TryLoad(path);
                    if (candidate == null)
                    {
                        if (File.Exists(path))
                            _log.LogWarning("session file exists but failed to load: " + path);
                        continue;
                    }
                    if (candidate.ExpiresUnixMs > 0)
                    {
                        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                        if (nowMs > candidate.ExpiresUnixMs)
                            continue;
                    }
                    if (info == null || candidate.WrittenUnixMs > info.WrittenUnixMs)
                    {
                        info = candidate;
                        source = path;
                    }
                }
                if (info == null)
                    return;
                if (info.WrittenUnixMs == _lastConsumedMs || info.WrittenUnixMs == _lastRaisedMs)
                    return;
                _lastRaisedMs = info.WrittenUnixMs;
                _log.LogInfo("new session from " + source + " token=" + Trunc(info.GameToken)
                    + " mode=" + info.Mode + " ctx=" + info.ContextId);
                NewSession?.Invoke(info);
            }
            catch (Exception ex)
            {
                _log.LogWarning("session poll failed: " + ex.Message);
            }
        }

        public void MarkConsumed(SessionInfo info)
        {
            if (info != null)
                _lastConsumedMs = info.WrittenUnixMs;
        }

        /// <summary>
        /// Delete every candidate session.ini (game-local + %APPDATA%). Used when a
        /// session ends so View/roam exit polls see the files gone and stale
        /// handshakes cannot be re-picked after MarkConsumed alone.
        /// Only removes a file when it still carries <paramref name="writtenUnixMs"/>
        /// (or when that is 0 = delete any present file) so a newer session written
        /// by the platform is never clobbered mid-handoff.
        /// </summary>
        public void DeleteSessionFiles(long writtenUnixMs = 0)
        {
            foreach (string path in _candidates)
            {
                try
                {
                    if (!File.Exists(path))
                        continue;
                    if (writtenUnixMs > 0)
                    {
                        SessionInfo onDisk = SessionFile.TryLoad(path);
                        if (onDisk == null || onDisk.WrittenUnixMs != writtenUnixMs)
                            continue;
                    }
                    File.Delete(path);
                    _log.LogInfo("session file deleted: " + path);
                }
                catch (Exception ex)
                {
                    _log.LogWarning("session file delete failed (" + path + "): " + ex.Message);
                }
            }
        }

        public bool AnySessionFilePresent()
        {
            try
            {
                foreach (string path in _candidates)
                {
                    if (File.Exists(path))
                        return true;
                }
            }
            catch { /* ignore */ }
            return false;
        }

        private static string Trunc(string s)
        {
            if (string.IsNullOrEmpty(s))
                return "";
            return s.Length <= 8 ? s : s.Substring(0, 8) + "…";
        }
    }
}
