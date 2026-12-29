using System;
using System.Collections.Generic;

namespace StatsOSD
{
    // One session per GPU selection or resume. A slow callback can only publish to its own session.
    internal sealed class SampleHistory
    {
        internal const int DurationMs = 60_000;
        private const int Capacity = 128; // 120 half-second samples plus timer jitter
        private readonly Queue<Sample> _samples = new(Capacity);
        private volatile Sample _latest;
        internal Sample Latest => _latest;
        internal string GpuId { get; }
        internal long StartedAt { get; } = Environment.TickCount64;

        internal SampleHistory(string gpuId) => GpuId = gpuId;

        internal void Record(Sample sample)
        {
            lock (_samples)
            {
                if (_latest?.Devices?.Gpu != sample.Devices?.Gpu) _samples.Clear();
                while (_samples.Count >= Capacity ||
                    (_samples.Count > 0 && _samples.Peek().CollectedAt < sample.CollectedAt - DurationMs))
                    _samples.Dequeue();
                _samples.Enqueue(sample);
                _latest = sample;
            }
        }

        // Only the open chart needs a snapshot. The UI never takes the hardware lock.
        internal Sample[] Snapshot(long now, Sample through)
        {
            lock (_samples)
            {
                while (_samples.Count > 0 && _samples.Peek().CollectedAt < now - DurationMs)
                    _samples.Dequeue();
                if (through == null) return Array.Empty<Sample>();
                var snapshot = _samples.ToArray();
                // A new reading can already be queued on the dispatcher, particularly
                // during navigation. The chart must stop at the displayed reading.
                if (!ReferenceEquals(through, _latest))
                    Array.Resize(ref snapshot, Array.LastIndexOf(snapshot, through) + 1);
                return snapshot;
            }
        }
    }
}
