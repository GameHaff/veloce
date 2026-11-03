using System;
using System.Threading;
using Veloce.Core.Logging;

namespace Veloce.Core.SingleInstance
{
    /// <summary>
    /// Guarantees a single running Veloce instance per user session. A second launch signals the
    /// first instance (via a named event) so it can bring its window to the foreground, then exits.
    /// </summary>
    public class SingleInstanceMutex : IDisposable
    {
        private const string MutexName = @"Local\Veloce_Gaming_System_Optimizer_Mutex";
        private const string ActivationEventName = @"Local\Veloce_Gaming_System_Optimizer_Activate";

        private Mutex? _mutex;
        private bool _hasHandle;
        private EventWaitHandle? _activationEvent;
        private RegisteredWaitHandle? _activationWait;

        /// <summary>Raised (on a thread-pool thread) when another instance asks this one to show itself.</summary>
        public event Action? ActivationRequested;

        public bool IsFirstInstance()
        {
            try
            {
                _mutex = new Mutex(true, MutexName, out bool createdNew);
                _hasHandle = createdNew;
            }
            catch (AbandonedMutexException)
            {
                // Prior instance crashed while holding the mutex; this instance now owns it.
                _hasHandle = true;
            }
            catch (Exception ex)
            {
                Logger.Warning($"SingleInstanceMutex creation exception: {ex.Message}. Allowing startup.", "SingleInstance");
                return true;
            }

            if (_hasHandle)
            {
                StartListeningForActivation();
            }
            return _hasHandle;
        }

        /// <summary>Asks the already running instance to show its main window.</summary>
        public static void SignalExistingInstance()
        {
            try
            {
                if (EventWaitHandle.TryOpenExisting(ActivationEventName, out var handle))
                {
                    using (handle)
                    {
                        handle.Set();
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Warning($"Failed to signal running instance: {ex.Message}", "SingleInstance");
            }
        }

        private void StartListeningForActivation()
        {
            try
            {
                _activationEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivationEventName);
                _activationWait = ThreadPool.RegisterWaitForSingleObject(
                    _activationEvent,
                    (_, _) => ActivationRequested?.Invoke(),
                    null,
                    Timeout.Infinite,
                    executeOnlyOnce: false);
            }
            catch (Exception ex)
            {
                Logger.Warning($"Activation listener unavailable: {ex.Message}", "SingleInstance");
            }
        }

        public void Dispose()
        {
            try { _activationWait?.Unregister(null); } catch { }
            try { _activationEvent?.Dispose(); } catch { }
            _activationWait = null;
            _activationEvent = null;

            if (_hasHandle && _mutex != null)
            {
                try { _mutex.ReleaseMutex(); } catch { }
            }
            try { _mutex?.Dispose(); } catch { }
            _mutex = null;
            _hasHandle = false;
        }
    }
}
