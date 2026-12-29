namespace Rebind.Services;

internal readonly record struct StickDirection(int X, int Y)
{
    public bool IsDiagonal => X != 0 && Y != 0;
}

// Owned by the worker thread. Both axes follow the same repeat cycle.
internal struct DirectionPulse
{
    private StickDirection _previous;
    private int _phase;

    public StickDirection Next(StickDirection held)
    {
        if (held == default)
        {
            this = default;
            return default;
        }

        // A short turn can fit entirely in the two quiet ticks. Let the first
        // sample of a changed direction through without queuing old inputs.
        if (held != _previous && _phase >= 3) _phase = 0;
        _previous = held;
        bool down = _phase < 3;
        _phase = (_phase + 1) % 5;
        return down ? held : default;
    }
}
