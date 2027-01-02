using System;
using System.Collections.Generic;
using System.Threading;
using Veloce.Core.Logging;

namespace Veloce.Core.SingleInstance
{
    public class SingleInstanceMutex : IDisposable
    {
        private const string MutexName = @"Local\Veloce_Gaming_System_Optimizer_Mutex";
        private static readonly HashSet<string> OwnedInProcess = new(StringComparer.Ordinal);
        private static readonly object ProcessLock = new();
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
            lock (ProcessLock)
            {
                if (OwnedInProcess.Contains(_mutexName))
                    return false;
            }

            try
            {
                _mutex = new Mutex(true, _mutexName, out bool createdNew);
                if (createdNew)
                {
                    _hasHandle = true;
                    lock (ProcessLock) OwnedInProcess.Add(_mutexName);
                    return true;
                }
                try
                {
                    _hasHandle = _mutex.WaitOne(0, false);
                    if (_hasHandle)
                    {
                        lock (ProcessLock) OwnedInProcess.Add(_mutexName);
                    }
                    return _hasHandle;
                }
                catch (AbandonedMutexException)
                {
                    // Prior instance abandoned mutex on crash; this instance now owns it
                    _hasHandle = true;
                    lock (ProcessLock) OwnedInProcess.Add(_mutexName);
                    return true;
                }
            }
            catch (AbandonedMutexException)
            {
                _hasHandle = true;
                lock (ProcessLock) OwnedInProcess.Add(_mutexName);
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
                lock (ProcessLock) OwnedInProcess.Remove(_mutexName);
                _hasHandle = false;
            }

            try { _mutex.Dispose(); }
            catch { }
            _mutex = null;
        }
    }
}
