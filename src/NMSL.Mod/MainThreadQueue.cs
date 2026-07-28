using System;
using System.Collections.Concurrent;
using BepInEx.Logging;

namespace NMSL.Mod
{
    /// <summary>
    /// Marshals work from background threads (net client) onto Unity's main thread.
    /// Post from any thread; Pump only from Update.
    /// </summary>
    internal sealed class MainThreadQueue
    {
        private readonly ConcurrentQueue<Action> _queue = new ConcurrentQueue<Action>();
        private readonly ManualLogSource _log;

        public MainThreadQueue(ManualLogSource log)
        {
            _log = log;
        }

        public void Post(Action action)
        {
            if (action != null)
                _queue.Enqueue(action);
        }

        /// <summary>Runs every pending action; one bad action never kills the pump.</summary>
        public void Pump()
        {
            Action action;
            while (_queue.TryDequeue(out action))
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    _log.LogError("Main-thread action failed: " + ex);
                }
            }
        }
    }
}
