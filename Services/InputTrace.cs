using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Rebind.Services
{
    internal readonly record struct InputTraceEntry(double ElapsedMs, string Channel, string Detail);

    internal readonly record struct RotationAverages(double Forward, double Back, double Left, double Right);

    internal sealed class RotationTiming
    {
        private struct Hold
        {
            private int _count;
            public double Mean { get; private set; }
            public void Add(double ms)
            {
                _count++;
                Mean += (ms - Mean) / _count;
            }
        }

        private Hold _forward, _back, _left, _right;
        private StickDirection _previous;
        private StickDirection? _current;
        private double _since;

        public RotationAverages Averages => new(_forward.Mean, _back.Mean, _left.Mean, _right.Mean);

        public bool Record(StickDirection next, double elapsedMs)
        {
            if (next == _current) return false;

            // Only measure complete turns through a single direction, e.g. AS → S → SD.
            // Starting, stopping or returning to the same diagonal doesn't count.
            if (_current is { } held && _previous.IsDiagonal && next.IsDiagonal)
            {
                double ms = elapsedMs - _since;
                if (_previous.X == -next.X && _previous.Y == next.Y && held == new StickDirection(0, next.Y))
                {
                    if (held.Y > 0) _forward.Add(ms);
                    else _back.Add(ms);
                }
                if (_previous.Y == -next.Y && _previous.X == next.X && held == new StickDirection(next.X, 0))
                {
                    if (held.X < 0) _left.Add(ms);
                    else _right.Add(ms);
                }
            }

            _previous = _current ?? default;
            _current = next;
            _since = elapsedMs;
            return true;
        }
    }

    internal sealed class InputTrace
    {
        private const int Capacity = 300;
        private readonly object _gate = new();
        private readonly Queue<InputTraceEntry> _entries = new(Capacity);
        private volatile bool _isCapturing;
        private long _startTicks;
        private RotationTiming _timing = new();
        private StickDirection? _lastStick;

        public bool IsCapturing => _isCapturing;

        public void Start()
        {
            lock (_gate)
            {
                _entries.Clear();
                _timing = new RotationTiming();
                _lastStick = null;
                _startTicks = Stopwatch.GetTimestamp();
                _isCapturing = true;
            }
        }

        public void Stop()
        {
            lock (_gate)
                _isCapturing = false;
        }

        public InputTraceEntry[] Snapshot()
        {
            lock (_gate)
                return _entries.ToArray();
        }

        public RotationAverages RotationAverages
        {
            get { lock (_gate) return _timing.Averages; }
        }

        public void Record(string channel, string detail)
        {
            lock (_gate)
            {
                if (_isCapturing) AddEntry(channel, detail);
            }
        }

        public void RecordStick(short x, short y)
        {
            lock (_gate)
            {
                if (!_isCapturing) return;
                double elapsedMs = Stopwatch.GetElapsedTime(_startTicks).TotalMilliseconds;
                var direction = new StickDirection(Math.Sign(x), Math.Sign(y));
                _timing.Record(direction, elapsedMs);
                if (_lastStick == direction) return;
                _lastStick = direction;
                AddEntry("Controller", $"Left stick X={x} Y={y}", elapsedMs);
            }
        }

        public void RecordKeyboardDirection(StickDirection direction)
        {
            lock (_gate)
            {
                if (!_isCapturing) return;
                double elapsedMs = Stopwatch.GetElapsedTime(_startTicks).TotalMilliseconds;
                if (_timing.Record(direction, elapsedMs))
                    AddEntry("Direction", $"Keyboard only X={direction.X} Y={direction.Y}", elapsedMs);
            }
        }

        private void AddEntry(string channel, string detail, double? elapsedMs = null)
        {
            if (_entries.Count == Capacity) _entries.Dequeue();
            _entries.Enqueue(new InputTraceEntry(elapsedMs ?? Stopwatch.GetElapsedTime(_startTicks).TotalMilliseconds, channel, detail));
        }
    }
}
