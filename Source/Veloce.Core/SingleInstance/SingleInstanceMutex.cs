using System;
using System.Threading;
using Veloce.Core.Logging;

namespace Veloce.Core.SingleInstance
{
    public class SingleInstanceMutex : IDisposable
    {
        private const string MutexName = @"Local\Veloce_Gaming_System_Optimizer_Mutex";
        private readonly string _mutexName;
        private Mutex? _mutex;
        private bool _hasHandle = false;

        public SingleInstanceMutex() : this(MutexName) { }

        internal SingleInstanceMutex(string mutexName)
        {
            _mutexName = mutexName;
        }

        public bool IsFirstInstance()
        {
            try
            {
                _mutex = new Mutex(true, _mutexName, out bool createdNew);
                if (createdNew)
                {
                    _hasHandle = true;
                    return true;
                }
                try
                {
                    _hasHandle = _mutex.WaitOne(0, false);
                    return _hasHandle;
                }
                catch (AbandonedMutexException)
                {
                    // Prior instance abandoned mutex on crash; this instance now owns it
                    _hasHandle = true;
                    return true;
                }
            }
            catch (AbandonedMutexException)
            {
                _hasHandle = true;
                return true;
            }
            catch (Exception ex)
            {
                Logger.Warning($"SingleInstanceMutex creation exception: {ex.Message}. Allowing startup.", "SingleInstance");
                return true;
            }
        }

        public void Dispose()
        {
            if (_mutex == null) return;

            if (_hasHandle)
            {
                try { _mutex.ReleaseMutex(); }
                catch { }
                _hasHandle = false;
            }

            try { _mutex.Dispose(); }
            catch { }
            _mutex = null;
        }
    }
}
