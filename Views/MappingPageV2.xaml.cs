using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Rebind.Core.Models;
using Rebind.Helpers;
using Rebind.Services;

namespace Rebind.Views
{
    public partial class MappingPageV2 : UserControl
    {
        private readonly ConfigManager _configManager;
        private readonly Action<string> _openExternal;
        private MappingConfig _config;
        private Button? _activeBindButton;
        private InputTestWindow? _inputTestWindow;
        private string? _previousBindValue;
        private bool _isLoadingConfig = true;
        private string? _configSaveError;
        private string? _validationError;
        private readonly DispatcherTimer _saveStatusTimer = new() { Interval = TimeSpan.FromSeconds(2) };
        private readonly DispatcherTimer _timingTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };

        public MappingPageV2() : this(target => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }))
        {
        }

        internal MappingPageV2(Action<string> openExternal)
        {
            InitializeComponent();
            _openExternal = openExternal;
            
            // Reuse the app's manager so the UI and engine share the same config state.
            _configManager = App.ConfigManager ?? new ConfigManager();
            _config = _configManager.LoadConfig();
            LoadConfigToUI();
            _isLoadingConfig = false;
            _timingTimer.Tick += (_, _) => SaveConfigFromUI();

            _saveStatusTimer.Tick += (_, _) =>
            {
                _saveStatusTimer.Stop();
                UpdateSaveStatus();
            };

            this.PreviewKeyDown += MappingPageV2_PreviewKeyDown;
            this.PreviewMouseDown += MappingPageV2_PreviewMouseDown;
            foreach (var tab in new[] { MovementTab, TechniquesTab, UtilitiesTab, SystemTab })
                tab.Checked += (_, _) => SectionScroll.ScrollToTop();

            UpdateSaveStatus();
            UpdateMapperStatus(App.KeyMapper?.IsEnabled == true);
            Loaded += (_, _) =>
            {
                if (App.KeyMapper != null) App.KeyMapper.OnToggleChanged += UpdateMapperStatus;
                UpdateMapperStatus(App.KeyMapper?.IsEnabled == true);
            };
            Unloaded += (_, _) =>
            {
                if (App.KeyMapper != null) App.KeyMapper.OnToggleChanged -= UpdateMapperStatus;
                _saveStatusTimer.Stop();
                CancelBind();
            };
        }

        private void UpdateMapperStatus(bool enabled)
        {
            var mapper = App.KeyMapper;
            EnabledText.Text = enabled ? "Enabled" : "Disabled";
            StatusDot.Fill = (Brush)FindResource(enabled ? "Success" : "Error");
            var warnings = new List<string>();
            if (mapper?.IsViGEmConnected != true)
                warnings.Add("ViGEmBus unavailable. Check the driver and restart the app.");
            if (mapper?.InputHookErrorMessage is string error)
                warnings.Add(error);
            SystemWarningText.Text = string.Join(Environment.NewLine, warnings);
            WarningPanel.Visibility = warnings.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateSaveStatus()
        {
            bool error = _validationError != null || _configSaveError != null;
            StatusText.Text = _activeBindButton != null ? "Press a key or mouse button. Esc cancels."
                : _validationError ?? (_configSaveError != null ? "Save failed" : "Autosave on");
            StatusText.ToolTip = _validationError ?? _configSaveError;
            StatusText.Foreground = (Brush)FindResource(_activeBindButton != null ? "Focus" : error ? "Error" : "Muted");
        }

        private void LoadConfigToUI()
        {
            btnForward.Content = _config.JoystickYPositive;
            btnBackward.Content = _config.JoystickYNegative;
            btnLeft.Content = _config.JoystickXNegative;
            btnRight.Content = _config.JoystickXPositive;
            btnJump.Content = _config.LeftBumper;
            btnToggle.Content = _config.ToggleShortcut;
            ToggleHint.Text = _config.ToggleShortcut;
            
            btnDPadUp.Content = _config.DPadUp;
            btnDPadDown.Content = _config.DPadDown;
            btnDPadRight.Content = _config.FastLootKey;
            btnInspect.Content = _config.InspectKey;
            btnTapStrafeKey.Content = _config.TapStrafeKey ?? "Space";
            
            togStrafe.IsChecked = _config.IsStrafeEnabled;
            togKeyboardOnly.IsChecked = _config.KeyboardOnlyStrafe;
            togJump.IsChecked = _config.IsJumpSpamEnabled;
            togMantleTiming.IsChecked = _config.UseAppMantleJumpTiming;
            if (_config.IsStrafeToggleMode)
                radStrafeToggle.IsChecked = true;
            else
                radStrafeHold.IsChecked = true;

            txtAutoJumpIntervalMs.Text = _config.AutoJumpIntervalMs.ToString();
            txtMantleJumpFps.Text = _config.MantleJumpFps.ToString();
            txtSuperglideFps.Text = _config.SuperglideFps.ToString();
            txtInspectDelayMs.Text = _config.InspectDelayMs.ToString();
        }

        private int ReadTiming(TextBox field, string name, int minimum, string unit)
        {
            bool valid = int.TryParse(field.Text, out int value) && value >= minimum;
            field.Tag = valid ? null : "Invalid";
            if (!valid) _validationError ??= $"{name} needs a whole number ≥ {minimum} {unit}";
            return value;
        }

        private bool SaveConfigFromUI()
        {
            _timingTimer.Stop();
            _saveStatusTimer.Stop();
            _validationError = null;
            int interval = ReadTiming(txtAutoJumpIntervalMs, "Jump", MappingConfig.MinimumAutoJumpIntervalMs, "ms");
            int mantle = ReadTiming(txtMantleJumpFps, "Mantle jump", MappingConfig.MinimumMantleJumpFps, "FPS");
            int glide = ReadTiming(txtSuperglideFps, "Superglide", MappingConfig.MinimumSuperglideFps, "FPS");
            int inspect = ReadTiming(txtInspectDelayMs, "Inspect", MappingConfig.MinimumInspectDelayMs, "ms");
            if (_validationError != null)
            {
                UpdateSaveStatus();
                return false;
            }

            // Commit the complete form together, retaining advanced settings from the JSON.
            var candidate = _config with
            {
                JoystickYPositive = btnForward.Content?.ToString(),
                JoystickYNegative = btnBackward.Content?.ToString(),
                JoystickXNegative = btnLeft.Content?.ToString(),
                JoystickXPositive = btnRight.Content?.ToString(),
                LeftBumper = btnJump.Content?.ToString(),
                ToggleShortcut = btnToggle.Content?.ToString(),
                DPadUp = btnDPadUp.Content?.ToString(),
                DPadDown = btnDPadDown.Content?.ToString(),
                FastLootKey = btnDPadRight.Content?.ToString(),
                InspectKey = btnInspect.Content?.ToString(),
                TapStrafeKey = btnTapStrafeKey.Content?.ToString(),
                IsStrafeEnabled = togStrafe.IsChecked == true,
                KeyboardOnlyStrafe = togKeyboardOnly.IsChecked == true,
                IsStrafeToggleMode = radStrafeToggle.IsChecked == true,
                IsJumpSpamEnabled = togJump.IsChecked == true,
                UseAppMantleJumpTiming = togMantleTiming.IsChecked == true,
                AutoJumpIntervalMs = interval,
                MantleJumpFps = mantle,
                SuperglideFps = glide,
                InspectDelayMs = inspect
            };
            if (!_configManager.TrySaveConfig(candidate, out _configSaveError))
            {
                UpdateSaveStatus();
                return false;
            }

            _config = candidate;
            App.KeyMapper?.ApplyConfig(candidate);
            ToggleHint.Text = candidate.ToggleShortcut;
            UpdateSaveStatus();
            return true;
        }

        private void Setting_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingConfig) return;
            // A disabled field must not leave the form impossible to save.
            if (togMantleTiming.IsChecked != true &&
                (!int.TryParse(txtMantleJumpFps.Text, out int fps) || fps < MappingConfig.MinimumMantleJumpFps))
                txtMantleJumpFps.Text = _config.MantleJumpFps.ToString();
            SaveConfigFromUI();
        }

        private void Timing_Changed(object sender, TextChangedEventArgs e)
        {
            if (_isLoadingConfig) return;
            _saveStatusTimer.Stop();
            UpdateSaveStatus();
            _timingTimer.Stop();
            _timingTimer.Start();
        }

        internal void FlushPendingEdits()
        {
            if (_timingTimer.IsEnabled) SaveConfigFromUI();
        }

        private void BindButton_Click(object sender, RoutedEventArgs e)
        {
            if (_activeBindButton != null) CancelBind();
            FlushPendingEdits();

            _activeBindButton = sender as Button;
            if (_activeBindButton != null)
            {
                _previousBindValue = _activeBindButton.Content?.ToString();
                _activeBindButton.Tag = "Active";
                _activeBindButton.Content = "Press…";
                _saveStatusTimer.Stop();
                UpdateSaveStatus();

                if (App.KeyMapper != null) App.KeyMapper.IsBindingMode = true;

                Keyboard.Focus(this);
            }
        }

        internal void CancelBind()
        {
            if (_activeBindButton == null) return;
            _activeBindButton.Content = _previousBindValue;
            _activeBindButton.Tag = null;
            _activeBindButton = null;
            _previousBindValue = null;
            if (App.KeyMapper != null) App.KeyMapper.IsBindingMode = false;
            UpdateSaveStatus();
        }

        private void MappingPageV2_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (_activeBindButton != null)
            {
                e.Handled = true;

                Key targetKey = e.Key == Key.System ? e.SystemKey : e.Key;

                if (targetKey == Key.Escape)
                {
                    CancelBind();
                    return;
                }

                string keyStr = KeyHelper.GetConfigKeyName(targetKey);
                CommitBind(keyStr);
            }
        }

        private void MappingPageV2_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_activeBindButton != null)
            {
                string? mouseStr = e.ChangedButton switch
                {
                    MouseButton.Middle   => "Mouse3",
                    MouseButton.XButton1 => "Mouse4",
                    MouseButton.XButton2 => "Mouse5",
                    _ => null
                };

                if (mouseStr != null)
                {
                    e.Handled = true;
                    CommitBind(mouseStr);
                }
                else if (e.OriginalSource is not Button b || b != _activeBindButton)
                {
                    CancelBind();
                }
            }
        }

        private void CommitBind(string keyStr)
        {
            _activeBindButton!.Content = keyStr;
            _activeBindButton.Tag = null;
            _activeBindButton = null;
            _previousBindValue = null;

            SaveConfigFromUI();
            if (App.KeyMapper != null) App.KeyMapper.IsBindingMode = false;
        }

        private void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            CancelBind();
            if (!SaveConfigFromUI())
            {
                foreach (var (field, tab) in new[] { (txtAutoJumpIntervalMs, MovementTab),
                    (txtMantleJumpFps, TechniquesTab), (txtSuperglideFps, TechniquesTab), (txtInspectDelayMs, UtilitiesTab) })
                {
                    if (field.Tag as string != "Invalid") continue;
                    tab.IsChecked = true;
                    field.Focus();
                    field.BringIntoView();
                    field.SelectAll();
                    break;
                }
                return;
            }

            StatusText.Text = "Config saved";
            StatusText.Foreground = (Brush)FindResource("Success");
            _saveStatusTimer.Stop();
            _saveStatusTimer.Start();
        }

        private void Link_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: string url }) return;
            try
            {
                _openExternal(url);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not open {url}\n{ex.Message}", "Link unavailable",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void VerifySetup_Click(object sender, RoutedEventArgs e)
        {
            FlushPendingEdits();
            new SetupWindow(_config, _validationError != null || _configSaveError != null)
                { Owner = Window.GetWindow(this) }.ShowDialog();
        }

        private void InputTestButton_Click(object sender, RoutedEventArgs e)
        {
            if (App.KeyMapper == null) return;
            if (_inputTestWindow != null)
            {
                if (_inputTestWindow.WindowState == WindowState.Minimized) _inputTestWindow.WindowState = WindowState.Normal;
                _inputTestWindow.Activate();
                return;
            }

            _inputTestWindow = new InputTestWindow(App.KeyMapper.InputTrace) { Owner = Window.GetWindow(this) };
            _inputTestWindow.Closed += (_, _) => _inputTestWindow = null;
            _inputTestWindow.Show();
        }

        private void ViewLogButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string logPath = KeyLogger.LogPath;
                if (!System.IO.File.Exists(logPath))
                {
                    string? dir = System.IO.Path.GetDirectoryName(logPath);
                    if (!string.IsNullOrEmpty(dir)) System.IO.Directory.CreateDirectory(dir);
                    using var file = System.IO.File.Open(logPath, System.IO.FileMode.OpenOrCreate,
                        System.IO.FileAccess.Write, System.IO.FileShare.ReadWrite);
                }

                _openExternal(logPath);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Unable to open log file: {ex.Message}", "Log Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}
