using System;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Rebind.Services;

namespace Rebind.Views
{
    public partial class InputTestWindow : Window
    {
        private readonly InputTrace _trace;
        private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
        private InputTraceEntry? _lastEntry;
        private RotationAverages? _lastAverages;

        internal InputTestWindow(InputTrace trace)
        {
            InitializeComponent();
            _trace = trace;
            ShowRotationTiming(default);
            _refreshTimer.Tick += (_, _) => RefreshTrace();
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) Close();
        }

        private void CopyButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(TraceText.Text);
                TraceHint.Text = "Trace copied to the clipboard.";
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                TraceHint.Text = "Clipboard busy. Try again or select the trace and press Ctrl+C.";
            }
        }

        private void CaptureButton_Click(object sender, RoutedEventArgs e)
        {
            if (_trace.IsCapturing)
            {
                _trace.Stop();
                _refreshTimer.Stop();
                RefreshTrace();
                CaptureButton.Content = "Start capture";
                CaptureStatus.Text = "Capture stopped";
                CaptureDot.Fill = (Brush)FindResource("Muted");
                EmptyTitle.Text = "No events captured";
                EmptyHint.Text = "Check your bindings and start capture again.";
                TraceHint.Text = "The last 300 events stay in memory.";
                return;
            }

            _trace.Start();
            _lastEntry = null;
            ShowRotationTiming(default);
            TraceText.Clear();
            TraceText.Visibility = Visibility.Collapsed;
            EmptyState.Visibility = Visibility.Visible;
            EmptyTitle.Text = "Waiting for input";
            EmptyHint.Text = "Press a mapped key or mouse button.";
            CopyButton.IsEnabled = false;
            CaptureButton.Content = "Stop capture";
            CaptureStatus.Text = "Capturing";
            CaptureDot.Fill = (Brush)FindResource("Success");
            TraceHint.Text = "Each gap is measured from the previous event.";
            _refreshTimer.Start();
        }

        private void RefreshTrace()
        {
            InputTraceEntry[] entries = _trace.Snapshot();
            if (entries.Length == 0 || _lastEntry == entries[^1]) return;
            _lastEntry = entries[^1];
            ShowRotationTiming(_trace.RotationAverages);

            var output = new StringBuilder("Elapsed ms      Gap ms  Source      Event").AppendLine();
            double? previousMs = null;
            foreach (InputTraceEntry entry in entries)
            {
                string gap = previousMs.HasValue ? FormattableString.Invariant($"{entry.ElapsedMs - previousMs.Value:F2}") : "–";
                output.AppendLine(FormattableString.Invariant($"{entry.ElapsedMs,10:F2}  {gap,10}  {entry.Channel,-10}  {entry.Detail}"));
                previousMs = entry.ElapsedMs;
            }

            EmptyState.Visibility = Visibility.Collapsed;
            TraceText.Visibility = Visibility.Visible;
            CopyButton.IsEnabled = true;
            TraceText.Text = output.ToString();
            TraceText.ScrollToEnd();
        }

        private readonly record struct TimingBar(string Label, string Time, double Fraction);

        internal void ShowRotationTiming(RotationAverages times)
        {
            if (_lastAverages == times) return;
            _lastAverages = times;
            double longest = Math.Max(Math.Max(times.Forward, times.Back), Math.Max(times.Left, times.Right));
            TimingBar Bar(string label, double ms) => ms > 0
                ? new(label, $"{ms:0.#} ms", ms / longest)
                : new(label, "—", 0);
            RotationBars.ItemsSource = new[]
            {
                Bar("Forward", times.Forward), Bar("Back", times.Back),
                Bar("Left", times.Left), Bar("Right", times.Right)
            };

            RotationHint.Text = "Roll through all eight directions to compare average holds between diagonals.";
            if (times.Forward > 0 && times.Back > 0 && times.Left > 0 && times.Right > 0)
            {
                double ratio = (times.Left + times.Right) / (times.Forward + times.Back);
                RotationHint.Text = ratio >= 1.05
                    ? $"Sideways holds last {ratio:0.0}× as long as forward and back holds."
                    : ratio <= 1 / 1.05
                        ? $"Forward and back holds last {1 / ratio:0.0}× as long as sideways holds."
                        : "Forward and back holds are within 5% of sideways holds.";
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            _refreshTimer.Stop();
            _trace.Stop();
            base.OnClosed(e);
        }
    }
}
