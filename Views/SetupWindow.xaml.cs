using System.Windows;
using Rebind.Core.Models;
using Rebind.Services;

namespace Rebind.Views;

public partial class SetupWindow : Window
{
    private readonly MappingConfig _config;
    private readonly bool _unsaved;
    private string _report = "";

    internal SetupWindow(MappingConfig config, bool unsaved)
    {
        InitializeComponent();
        _config = config;
        _unsaved = unsaved;
        Loaded += RunChecks;
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
    }

    private async void RunChecks(object sender, RoutedEventArgs e)
    {
        Recheck.IsEnabled = Copy.IsEnabled = false;
        Summary.Text = "Checking local settings…";
        Rows.ItemsSource = null;
        Note.Text = "The report excludes account IDs, paths and logs. Nothing is sent.";
        try
        {
            var app = App.KeyMapper!;
            var checks = await Task.Run(() => SetupVerifier.Run(_config, app.IsViGEmConnected,
                app.InputHookErrorMessage == null, app.IsEnabled));
            if (_unsaved)
                checks.Insert(0, new("Unsaved edits", "Fix", "Close this window and correct the form. Checks use the last applied settings."));
            ShowResults(checks);
        }
        catch (Exception)
        {
            Summary.Text = "Unable to complete the check. Restart zwroeCFG and try again.";
        }
        finally { Recheck.IsEnabled = true; }
    }

    internal void ShowResults(List<SetupCheck> checks)
    {
        checks = checks.OrderBy(c => c.Status switch { SetupVerifier.Fix => 0, SetupVerifier.Review => 1, _ => 2 }).ToList();
        Rows.ItemsSource = checks;
        Summary.Text = $"{checks.Count(c => c.Status == SetupVerifier.Pass)} passed   ·   {checks.Count(c => c.Status == SetupVerifier.Fix)} to fix   ·   {checks.Count(c => c.Status == SetupVerifier.Review)} to check";
        string strafe = !_config.IsStrafeEnabled ? "off" : _config.IsStrafeToggleMode ? "toggle" : "hold";
        string jump = _config.IsJumpSpamEnabled ? $"{_config.AutoJumpIntervalMs} ms" : "off";
        _report = "zwroeCFG setup · Local checks only\n" + Summary.Text + "\n" +
            $"Tap strafe {strafe} · Keyboard only {(_config.KeyboardOnlyStrafe ? "on" : "off")} · Auto jump {jump}\n" +
            string.Join("\n", checks.Select(c => $"[{c.Status}] {c.Name} — {c.Detail}"));
        Copy.IsEnabled = true;
    }

    private void CopyReport(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_report);
            Note.Text = "Copied. Paste the report into Discord to share it.";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            Note.Text = "Clipboard busy. Try copying again.";
        }
    }
}
