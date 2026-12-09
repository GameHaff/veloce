using System;
using System.Collections.Generic;

namespace Veloce.Hardware
{
    /// <summary>
    /// Pure per-interface network throughput calculator.
    ///
    /// Baselines are kept per interface id and deltas are computed per interface
    /// before summing, so adding or removing a NIC cannot spike the result.
    /// A newly seen interface only registers its current counters as a baseline
    /// and contributes nothing on that tick. Counter resets (delta &lt; 0) are
    /// clamped to zero, and the first sample always reports 0.0.
    /// This class owns no OS resources and performs no I/O, so it is unit
    /// testable with an injected clock and synthetic counter snapshots.
    /// </summary>
    public sealed class NetworkThroughputCalculator
    {
        private const double BitsPerMegabit = 1_000_000.0;
        private const double MinElapsedSeconds = 0.001;

        private readonly Func<DateTime> _clock;
        private readonly Dictionary<string, (long BytesReceived, long BytesSent)> _baselines = new(StringComparer.Ordinal);
        private DateTime _lastSampleTime;
        private bool _hasBaseline;

        public NetworkThroughputCalculator(Func<DateTime>? clock = null)
        {
            _clock = clock ?? (() => DateTime.UtcNow);
        }

        public (double DownloadMbps, double UploadMbps) Update(
            IReadOnlyDictionary<string, (long BytesReceived, long BytesSent)> current)
        {
            var now = _clock();
            if (!_hasBaseline)
            {
                RegisterBaselines(current);
                _lastSampleTime = now;
                _hasBaseline = true;
                return (0.0, 0.0);
            }

            var elapsedSeconds = (now - _lastSampleTime).TotalSeconds;
            if (elapsedSeconds <= MinElapsedSeconds)
            {
                // Extremely short (or non-advancing) interval: never divide by
                // ~0. Discard the window by moving the baselines forward.
                RegisterBaselines(current);
                _lastSampleTime = now;
                return (0.0, 0.0);
            }

            long receivedDelta = 0;
            long sentDelta = 0;
            foreach (var (id, counters) in current)
            {
                if (_baselines.TryGetValue(id, out var baseline))
                {
                    // Counter reset / reconnect: a negative delta is clamped to 0.
                    receivedDelta += Math.Max(0, counters.BytesReceived - baseline.BytesReceived);
                    sentDelta += Math.Max(0, counters.BytesSent - baseline.BytesSent);
                }
            }

            RegisterBaselines(current);
            _lastSampleTime = now;

            double downloadMbps = Math.Round(receivedDelta * 8.0 / (elapsedSeconds * BitsPerMegabit), 1);
            double uploadMbps = Math.Round(sentDelta * 8.0 / (elapsedSeconds * BitsPerMegabit), 1);
            return (downloadMbps, uploadMbps);
        }

        private void RegisterBaselines(IReadOnlyDictionary<string, (long BytesReceived, long BytesSent)> current)
        {
            _baselines.Clear();
            foreach (var (id, counters) in current)
                _baselines[id] = counters;
        }
    }
}
