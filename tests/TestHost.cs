using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using Nefarius.ViGEm.Client.Targets.Xbox360;
using Rebind.Services;

namespace Rebind
{
    internal static class App
    {
        internal static string DataDirectory { get; } =
            Path.Combine(AppContext.BaseDirectory, $"test-data-{Guid.NewGuid():N}");
        internal static ConfigManager ConfigManager { get; } = new();
        internal static KeyMapperService? KeyMapper { get; set; }
    }
}

namespace Rebind.Services
{
    public class KeyboardHook : IDisposable
    {
        public bool IsInstalled => true;
        public string? ErrorMessage => null;
        public event Func<int, bool, bool>? KeyEvent;
        public bool Press(int key) => KeyEvent?.Invoke(key, true) ?? false;
        public bool Release(int key) => KeyEvent?.Invoke(key, false) ?? false;
        public void Dispose() { }

        public static readonly ConcurrentDictionary<byte, bool> Output = new();
        private static readonly AutoResetEvent OutputChanged = new(false);
        internal static void Send(byte virtualKey, byte scanCode, uint flags)
        {
            Output[scanCode] = (flags & 2) == 0;
            OutputChanged.Set();
        }

        // Polling at Windows timer intervals can miss every short key-down in a pulse train.
        internal static bool WaitForDown(byte scan, byte? other = null)
        {
            long deadline = Environment.TickCount64 + 1000;
            while (!Output.GetValueOrDefault(scan) || (other.HasValue && !Output.GetValueOrDefault(other.Value)))
            {
                long remaining = deadline - Environment.TickCount64;
                if (remaining <= 0 || !OutputChanged.WaitOne((int)remaining)) return false;
            }
            return true;
        }
    }

    public sealed class MouseHook : KeyboardHook { }

    public sealed class ViGEmService : IDisposable
    {
        public bool IsConnected => true;
        public volatile short X, Y;
        public int Reports;
        public int NeutralY;
        public ConcurrentQueue<(long Ticks, short X, short Y)> StickReports { get; } = new();
        public Action<short, short>? OnStickReport;

        public void SetLeftStick(short x, short y)
        {
            StickReports.Enqueue((Stopwatch.GetTimestamp(), x, y));
            OnStickReport?.Invoke(x, y);
            X = x;
            Y = y;
            if (y == 0) Interlocked.Increment(ref NeutralY);
            Interlocked.Increment(ref Reports);
        }

        public void SetButton(Xbox360Button button, bool pressed) { }
        public void Dispose() { }
    }
}
