using System;
using System.Threading;
using Veloce.Core.Logging;

namespace Veloce.Core.SingleInstance
{
    public class SingleInstanceMutex : IDisposable
    {
        // Local namespace limits ownership to the current Windows session.
        private const string MutexName = @"Local\Veloce_Gaming_System_Optimizer_Mutex";
        private Mutex? _mutex;
        private bool _hasHandle;

        public bool IsFirstInstance()
        {
            try
            {
                _mutex = new Mutex(true, MutexName, out bool createdNew);
                _hasHandle = createdNew;
                return createdNew;
            }
            catch (AbandonedMutexException)
            {
                // Prior instance abandoned the mutex on crash; this instance now owns it.
                _hasHandle = true;
                return true;
            }
            catch (Exception ex)
            {
                Logger.Error($"SingleInstanceMutex creation exception: {ex.Message}. Refusing startup to prevent a duplicate instance.", "SingleInstance");
                return false;
            }
        }

        public void Dispose()
        {
            if (_mutex == null) return;

            if (_hasHandle)
            {
                try
                {
                    _mutex.ReleaseMutex();
                }
                catch { }
            }

            try
            {
                _mutex.Dispose();
            }
            catch { }
            _mutex = null;
            _hasHandle = false;
        }
    }
}
