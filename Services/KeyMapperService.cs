using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Rebind.Core.Models;
using Rebind.Helpers;
using Nefarius.ViGEm.Client.Targets.Xbox360;

namespace Rebind.Services
{
    public class KeyMapperService : IDisposable
    {
        [DllImport("winmm.dll")]
        private static extern uint timeBeginPeriod(uint period);
        [DllImport("winmm.dll")]
        private static extern uint timeEndPeriod(uint period);

        // High-resolution waitable timers are available on Windows 10 1803 and later.
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateWaitableTimerEx(IntPtr attrs, IntPtr name, uint flags, uint access);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetWaitableTimer(IntPtr hTimer, ref long dueTime, int period, IntPtr callback, IntPtr arg, bool resume);
        [DllImport("kernel32.dll")]
        private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMs);
        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr hObject);

        private const uint CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x00000002;
        private const uint TIMER_ALL_ACCESS = 0x1F0003;
        private const uint WAIT_OBJECT_0 = 0x00000000;

        private const int KEYEVENTF_KEYUP = 0x0002;
        private const uint KEYEVENTF_SCANCODE = 0x0008;
        private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        private const byte VK_E = 0x45;
        private static readonly ScanCode SCAN_E = new(0x12, false);
        private const byte VK_N = 0x4E;
        private static readonly ScanCode SCAN_N = new(0x31, false);

        private ScanCode _scanForward = new(0x17, false);
        private ScanCode _scanBackward = new(0x25, false);
        private ScanCode _scanLeft = new(0x24, false);
        private ScanCode _scanRight = new(0x26, false);
        private ScanCode _scanJump = new(0x15, false);

        private readonly KeyboardHook _keyboardHook;
        private readonly MouseHook _mouseHook;
        private readonly ViGEmService _vigemService;
        private readonly ConfigManager _configManager;

        private volatile MappingConfig? _config;
        private volatile bool _isEnabled = true;
        private volatile bool _isReloading;

        public bool IsEnabled => _isEnabled && IsViGEmConnected;

        internal InputTrace InputTrace { get; } = new();

        public bool IsViGEmConnected => _vigemService.IsConnected;

        public string? InputHookErrorMessage
        {
            get
            {
                var errors = new List<string>();
                if (!_keyboardHook.IsInstalled)
                    errors.Add($"Keyboard hook: {_keyboardHook.ErrorMessage ?? "installation failed"}");
                if (!_mouseHook.IsInstalled)
                    errors.Add($"Mouse hook: {_mouseHook.ErrorMessage ?? "installation failed"}");
                return errors.Count == 0 ? null : string.Join(Environment.NewLine, errors);
            }
        }

        // Binding mode lets the UI capture a key without the hook blocking it.
        public bool IsBindingMode
        {
            get => _isBindingMode;
            set
            {
                if (_isBindingMode == value) return;
                _isBindingMode = value;
                if (!IsEnabled) return;
                if (value)
                    ClearVirtualInputs(keepMovement: true);
                else
                {
                    UpdateMovementOutput();
                    _macroWake.Set();
                }
            }
        }

        private volatile bool _isBindingMode;

        private int _toggleKeyVk;
        // Both hooks run on the UI thread. A null generation means the original press passed through.
        private readonly Dictionary<int, long?> _physicalKeyDowns = new();
        private int _strafeKeyVk;
        private int _jumpKeyVk;
        private int _moveLeftVk;
        private int _moveRightVk;
        private int _backVk;
        private int _mantleJumpKeyVk;
        private int _superglideKeyVk;
        private int _tapStrafeTriggerVk;

        private Dictionary<int, Action<bool>> _keyPressActions;
        private readonly object _mappingLock = new object();
        private readonly object _scanCodeLock = new object();
        private readonly object _lifecycleLock = new object();
        private readonly object _controllerLock = new object();
        private readonly object _movementOutputLock = new object();
        private long _inputGeneration;

        private readonly Thread _macroThread;
        private readonly AutoResetEvent _macroWake = new(false);
        private volatile bool _isRunning = true;
        private volatile bool _isJumpKeyPressed = false;
        private enum StrafeState { Idle, Active, ReleasingKeyboard }
        private volatile StrafeState _strafeState;
        private bool _isSuperglideRunning;
        private volatile bool _isMantleJumpRunning;
        private long _jumpPressId;

        private int _macroCounter = 0;
        private readonly Stopwatch _loopTimer = Stopwatch.StartNew();
        private readonly IntPtr _hrTimer;
        private bool _jumpState;
        private long _nextJumpToggleTicks;
        private volatile bool _lootState = false;
        private volatile bool _isLootKeyPressed = false;
        private volatile bool _inspectState = false;
        private volatile bool _isInspectKeyPressed = false;
        private long _lastInspectToggleMs = 0;

        private readonly object _stackLock = new object();
        private readonly List<int> _horizontalStack = new(2);
        private readonly List<int> _verticalStack = new(2);

        private bool _regularJumpDown;
        private bool _techniqueJumpDown;

        private short _lastLoggedJoyX = 0;
        private short _lastLoggedJoyY = 0;

        private readonly Dictionary<ScanCode, bool> _scanCodeStates = new Dictionary<ScanCode, bool>();

        public event Action<bool>? OnToggleChanged;

        public KeyMapperService(ConfigManager configManager, KeyboardHook keyboardHook, MouseHook mouseHook, ViGEmService vigemService)
        {
            _configManager = configManager;
            _keyboardHook = keyboardHook;
            _mouseHook = mouseHook;
            _vigemService = vigemService;
            _keyPressActions = new Dictionary<int, Action<bool>>();

            timeBeginPeriod(1);

            // Prefer a Windows high-resolution timer so the 3 ms loop can sleep without losing precision.
            _hrTimer = CreateWaitableTimerEx(IntPtr.Zero, IntPtr.Zero,
                CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);

            ReloadConfig();

            _macroThread = new Thread(MacroLoop) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
            _macroThread.Start();

            _keyboardHook.KeyEvent += HandleKeyEvent;
            _mouseHook.KeyEvent += HandleKeyEvent;
        }

        public void ReloadConfig() => ApplyConfig(_configManager.LoadConfig());

        internal void ApplyConfig(MappingConfig settings)
        {
            lock (_lifecycleLock)
            {
                if (_config == settings) return;
                _isReloading = true;
                try
                {
                    var oldLeft = _moveLeftVk;
                    var oldRight = _moveRightVk;
                    var oldForward = _strafeKeyVk;
                    var oldBack = _backVk;
                    ClearVirtualInputs(keepMovement: true);
                    _config = settings with { };

                    _toggleKeyVk = KeyHelper.GetVirtualKeyCode(_config.ToggleShortcut ?? "Insert");
                    _strafeKeyVk = KeyHelper.GetVirtualKeyCode(_config.JoystickYPositive ?? "W");
                    _jumpKeyVk = KeyHelper.GetVirtualKeyCode(_config.LeftBumper ?? "Space");
                    _moveLeftVk = KeyHelper.GetVirtualKeyCode(_config.JoystickXNegative ?? "A");
                    _moveRightVk = KeyHelper.GetVirtualKeyCode(_config.JoystickXPositive ?? "D");
                    _backVk = KeyHelper.GetVirtualKeyCode(_config.JoystickYNegative ?? "S");
                    _tapStrafeTriggerVk = KeyHelper.GetVirtualKeyCode(_config.TapStrafeKey ?? _config.LeftBumper ?? "Space");

                    _scanForward  = KeyHelper.GetScanCode(_config.TapStrafeForward  ?? "I", new ScanCode(0x17, false));
                    _scanBackward = KeyHelper.GetScanCode(_config.TapStrafeBackward ?? "K", new ScanCode(0x25, false));
                    _scanLeft     = KeyHelper.GetScanCode(_config.TapStrafeLeft     ?? "J", new ScanCode(0x24, false));
                    _scanRight    = KeyHelper.GetScanCode(_config.TapStrafeRight    ?? "L", new ScanCode(0x26, false));
                    _scanJump     = KeyHelper.GetScanCode(_config.TapStrafeJump     ?? "Y", new ScanCode(0x15, false));

                    lock (_mappingLock)
                    {
                        BuildMappingCache();
                    }

                    // Only carry a press into the same direction. Never replay a held key
                    // as a newly assigned action, or change last-pressed priority.
                    lock (_stackLock)
                    {
                        if (oldLeft != _moveLeftVk) _horizontalStack.Remove(oldLeft);
                        if (oldRight != _moveRightVk) _horizontalStack.Remove(oldRight);
                        if (oldForward != _strafeKeyVk) _verticalStack.Remove(oldForward);
                        if (oldBack != _backVk) _verticalStack.Remove(oldBack);
                    }
                    if (IsEnabled && !IsBindingMode) UpdateMovementOutput();

                    // Invalidate any macro iteration that observed the cleared state
                    // before the newly loaded bindings were installed.
                    Interlocked.Increment(ref _inputGeneration);
                }
                finally
                {
                    _isReloading = false;
                    _macroWake.Set();
                }
            }
        }

        private void BuildMappingCache()
        {
            if (_config == null) return;
            _keyPressActions.Clear();

            _mantleJumpKeyVk = KeyHelper.GetVirtualKeyCode(_config.DPadUp ?? "X");
            _superglideKeyVk = KeyHelper.GetVirtualKeyCode(_config.DPadDown ?? "V");
            AddMapping(_config.DPadLeft, isDown => SetControllerButton(Xbox360Button.Left, isDown));
            AddMapping(_config.DPadRight, isDown => SetControllerButton(Xbox360Button.Right, isDown));
            AddMapping(_config.Guide, isDown => SetControllerButton(Xbox360Button.Guide, isDown));
            AddMapping(_config.FastLootKey, isDown => _isLootKeyPressed = isDown);
            AddMapping(_config.InspectKey, isDown => _isInspectKeyPressed = isDown);
        }

        private void AddMapping(string? keyString, Action<bool> action)
        {
            if (keyString == null) return;
            int vkCode = KeyHelper.GetVirtualKeyCode(keyString);
            if (vkCode != -1)
            {
                if (_keyPressActions.ContainsKey(vkCode)) _keyPressActions[vkCode] += action;
                else _keyPressActions[vkCode] = action;
            }
        }

        private bool HandleKeyEvent(int vkCode, bool isDown)
        {
            bool traceInput = InputTrace.IsCapturing && IsConfiguredInput(vkCode);
            if (traceInput)
            {
                string edge = isDown ? (_physicalKeyDowns.ContainsKey(vkCode) ? "repeat" : "down") : "up";
                InputTrace.Record("Input", $"{KeyHelper.GetInputName(vkCode)} {edge}");
            }

            bool handled = HandlePhysicalKey(vkCode, isDown);
            if (traceInput && !handled)
                InputTrace.Record("Routing", "Passed through");
            return handled;
        }

        private bool IsConfiguredInput(int vkCode)
        {
            if (vkCode == _toggleKeyVk || vkCode == _jumpKeyVk || vkCode == _tapStrafeTriggerVk ||
                vkCode == _mantleJumpKeyVk || vkCode == _superglideKeyVk || vkCode == _strafeKeyVk ||
                vkCode == _backVk || vkCode == _moveLeftVk || vkCode == _moveRightVk)
                return true;

            lock (_mappingLock)
                return _keyPressActions.ContainsKey(vkCode);
        }

        private bool HandlePhysicalKey(int vkCode, bool isDown)
        {
            if (isDown)
            {
                if (_physicalKeyDowns.TryGetValue(vkCode, out long? originalGeneration))
                    return originalGeneration.HasValue;

                bool handled = HandleMappedKeyEvent(vkCode, true);
                _physicalKeyDowns[vkCode] = handled ? Interlocked.Read(ref _inputGeneration) : null;
                if (handled) _macroWake.Set();
                return handled;
            }

            if (!_physicalKeyDowns.Remove(vkCode, out long? generation) || !generation.HasValue)
                return false;

            // Movement can survive a settings change. Release the original hold
            // even during binding, without firing a different action on key-up.
            bool wasMovement;
            lock (_stackLock)
                wasMovement = _horizontalStack.Remove(vkCode) || _verticalStack.Remove(vkCode);
            if (wasMovement)
            {
                if (IsEnabled && !IsBindingMode) UpdateMovementOutput();
            }
            else if (generation.Value == Interlocked.Read(ref _inputGeneration))
                HandleMappedKeyEvent(vkCode, false);
            _macroWake.Set();
            return true;
        }

        private bool HandleMappedKeyEvent(int vkCode, bool isDown)
        {
            if (IsBindingMode || !IsViGEmConnected || _config == null) return false;

            if (vkCode == _toggleKeyVk)
            {
                if (isDown)
                {
                    KeyLogger.Log($"PHYSICAL: DOWN - VK: {vkCode}");
                    _isEnabled = !_isEnabled;
                    if (!_isEnabled) ClearVirtualInputs();
                    OnToggleChanged?.Invoke(IsEnabled);
                }
                return true;
            }

            if (!_isEnabled) return false;

            // Superglide needs crouch and jump separated by one configured frame.
            if (vkCode == _superglideKeyVk)
            {
                if (isDown) StartSuperglide(_config.SuperglideFps);
                return true;
            }

            if (isDown && (vkCode == _moveLeftVk || vkCode == _moveRightVk))
            {
                PressMovement(_horizontalStack, vkCode);
                return true;
            }

            if (_config.IsStrafeEnabled && vkCode == _tapStrafeTriggerVk && _tapStrafeTriggerVk != _jumpKeyVk)
            {
                KeyLogger.Log($"PHYSICAL TAP STRAFE KEY: {(isDown ? "DOWN" : "UP")} - VK: {vkCode}");
                HandleStrafeTrigger(isDown, _config);
                return true;
            }

            if (vkCode == _jumpKeyVk)
            {
                KeyLogger.Log($"PHYSICAL: {(isDown ? "DOWN" : "UP")} - VK: {vkCode}");
                // Finish jump output before the worker sees a shared trigger release.
                HandleJump(isDown, _config.IsJumpSpamEnabled);
                if (_config.IsStrafeEnabled && _tapStrafeTriggerVk == _jumpKeyVk)
                    HandleStrafeTrigger(isDown, _config);
                else
                    UpdateMovementOutput();
                return true;
            }

            if (isDown && (vkCode == _strafeKeyVk || vkCode == _backVk))
            {
                PressMovement(_verticalStack, vkCode);
                return true;
            }

            if (vkCode == _mantleJumpKeyVk)
            {
                if (!_config.UseAppMantleJumpTiming)
                    SetControllerButton(Xbox360Button.Up, isDown);
                else if (isDown)
                    StartMantleJump(_config.MantleJumpFps);
                return true;
            }

            Action<bool>? action = null;
            lock (_mappingLock)
            {
                _keyPressActions.TryGetValue(vkCode, out action);
            }

            if (action != null)
            {
                action.Invoke(isDown);
                return true;
            }

            return false;
        }

        private void HandleStrafeTrigger(bool isDown, MappingConfig config)
        {
            if (config.IsStrafeToggleMode && !isDown) return;
            bool active = config.IsStrafeToggleMode ? _strafeState != StrafeState.Active : isDown;
            if (config.KeyboardOnlyStrafe)
            {
                // Steam can map the stick to the same keys. Keep it centered until
                // the worker finishes the last keyboard release, even during a turn.
                lock (_controllerLock)
                {
                    if (active) SetMovementAxes(0, 0);
                    _strafeState = active ? StrafeState.Active : StrafeState.ReleasingKeyboard;
                }
            }
            else
            {
                if (active) UpdateMovementOutput();
                _strafeState = active ? StrafeState.Active : StrafeState.Idle;
            }
            if (config.IsStrafeToggleMode)
                KeyLogger.Log($"TAP STRAFE TOGGLE MODE: Active={active}");
        }

        private void StartSuperglide(int configuredFps)
        {
            long generation;
            long target;
            lock (_lifecycleLock)
            {
                if (_isSuperglideRunning || _isMantleJumpRunning) return;
                _isSuperglideRunning = true;
                generation = Interlocked.Read(ref _inputGeneration);
                SetControllerButton(Xbox360Button.Down, true);
                target = _loopTimer.ElapsedTicks + Stopwatch.Frequency / Math.Max(MappingConfig.MinimumSuperglideFps, configuredFps);
            }

            Task.Run(() =>
            {
                if (!RunTechniqueStep(generation, target, () =>
                {
                    SetControllerButton(Xbox360Button.Down, false);
                    SetJumpOutput(true, generation, technique: true);
                })) return;

                Thread.Sleep(16);
                RunForGeneration(generation, () =>
                {
                    SetJumpOutput(false, generation, technique: true);
                    _isSuperglideRunning = false;
                });
                KeyLogger.Log("SUPERGLIDE: Jump fired");
            });
        }

        private void StartMantleJump(int configuredFps)
        {
            long generation;
            long start;
            long fps = Math.Max(MappingConfig.MinimumMantleJumpFps, configuredFps);
            long frameTicks = Math.Max(1, Stopwatch.Frequency / fps);
            // Preserve the Steam layout's 5 ms and 51 ms offsets at the 144 FPS baseline.
            long cancelOffset = Stopwatch.Frequency * 5 * 144 / (1000 * fps);
            long interactOffset = Stopwatch.Frequency * 51 * 144 / (1000 * fps);
            lock (_lifecycleLock)
            {
                if (_isSuperglideRunning || _isMantleJumpRunning) return;
                generation = Interlocked.Read(ref _inputGeneration);
                if (_lootState)
                {
                    SendVirtualKey(VK_E, SCAN_E, false, generation);
                    _lootState = false;
                }
                lock (_scanCodeLock)
                {
                    SetTapStrafeDirections(default, generation);
                    _isMantleJumpRunning = true;
                    SendScanCode(_scanForward, true, expectedGeneration: generation);
                    start = _loopTimer.ElapsedTicks;
                }
            }

            Task.Run(() =>
            {
                if (!RunTechniqueStep(generation, start + cancelOffset, () =>
                {
                    SendScanCode(_scanForward, false, expectedGeneration: generation);
                    SendScanCode(_scanBackward, true, expectedGeneration: generation);
                })) return;

                if (!RunTechniqueStep(generation, _loopTimer.ElapsedTicks + frameTicks,
                    () => SendScanCode(_scanBackward, false, expectedGeneration: generation))) return;

                if (!RunTechniqueStep(generation, start + interactOffset, () =>
                {
                    SendScanCode(SCAN_E, true, expectedGeneration: generation);
                    SetJumpOutput(true, generation, technique: true);
                })) return;

                if (!RunTechniqueStep(generation, _loopTimer.ElapsedTicks + frameTicks, () =>
                {
                    SendScanCode(SCAN_E, false, expectedGeneration: generation);
                    SetJumpOutput(false, generation, technique: true);
                })) return;

                if (!RunTechniqueStep(generation, _loopTimer.ElapsedTicks + frameTicks,
                    () => SetJumpOutput(true, generation, technique: true))) return;

                RunTechniqueStep(generation, _loopTimer.ElapsedTicks + frameTicks, () =>
                {
                    SetJumpOutput(false, generation, technique: true);
                    _isMantleJumpRunning = false;
                });
            });
        }

        private bool RunTechniqueStep(long generation, long target, Action action)
        {
            // Count from the preceding input so scheduling the worker does not add a full delay.
            long remainingTicks = target - _loopTimer.ElapsedTicks;
            if (remainingTicks > 0)
                Thread.Sleep((int)(800.0 * remainingTicks / Stopwatch.Frequency));
            while (Interlocked.Read(ref _inputGeneration) == generation && _loopTimer.ElapsedTicks < target)
                Thread.SpinWait(10);

            return RunForGeneration(generation, action);
        }

        private void HandleJump(bool isDown, bool spamEnabled)
        {
            lock (_lifecycleLock)
            {
                _isJumpKeyPressed = isDown;
                long pressId = ++_jumpPressId;
                long generation = Interlocked.Read(ref _inputGeneration);

                if (!isDown)
                {
                    _jumpState = false;
                    _nextJumpToggleTicks = 0;
                    SetJumpOutput(false, generation);
                }
                else if (!spamEnabled)
                {
                    SetJumpOutput(true, generation);
                    _ = ReleaseJumpPulseAsync(generation, pressId);
                }
            }
        }

        private async Task ReleaseJumpPulseAsync(long generation, long pressId)
        {
            await Task.Delay(30).ConfigureAwait(false);
            RunForGeneration(generation, () =>
            {
                if (pressId == _jumpPressId)
                    SetJumpOutput(false, generation);
            });
        }

        private void SetJumpOutput(bool isDown, long generation, bool technique = false)
        {
            lock (_scanCodeLock)
            {
                if (_isReloading || generation != Interlocked.Read(ref _inputGeneration)) return;

                // Steam Input turbos Left Bumper. Emit only the configured keyboard Jump.
                if (technique) _techniqueJumpDown = isDown;
                else _regularJumpDown = isDown;
                SendScanCode(_scanJump, _regularJumpDown || _techniqueJumpDown);
            }
        }

        private void SetTapStrafeDirections(StickDirection direction, long generation)
        {
            lock (_scanCodeLock)
            {
                if (_isMantleJumpRunning) return;
                SendScanCode(_scanForward, direction.Y > 0, expectedGeneration: generation);
                SendScanCode(_scanBackward, direction.Y < 0, expectedGeneration: generation);
                SendScanCode(_scanLeft, direction.X < 0, expectedGeneration: generation);
                SendScanCode(_scanRight, direction.X > 0, expectedGeneration: generation);
            }
        }

        private void PressMovement(List<int> stack, int vkCode)
        {
            // HandlePhysicalKey already filters auto-repeat.
            lock (_stackLock)
                stack.Add(vkCode);
            UpdateMovementOutput();
        }

        // Caller holds _stackLock. Resolve last-pressed priority identically for both outputs.
        private StickDirection HeldDirectionLocked()
        {
            int x = _horizontalStack.Count == 0 ? 0 : _horizontalStack[^1] == _moveLeftVk ? -1 : 1;
            int y = _verticalStack.Count == 0 ? 0 : _verticalStack[^1] == _strafeKeyVk ? 1 : -1;
            return new StickDirection(x, y);
        }

        private void UpdateMovementOutput(bool forceRefresh = false, long? expectedGeneration = null)
        {
            bool shouldLog = false;
            short rawX = 0;
            short rawY = 0;
            short joyX = 0;
            short joyY = 0;
            StickDirection held;

            lock (_movementOutputLock)
            {
                lock (_stackLock)
                    held = HeldDirectionLocked();

                rawY = (short)(held.Y > 0 ? 32767 : (held.Y < 0 ? -32768 : 0));
                rawX = (short)(held.X > 0 ? 32767 : (held.X < 0 ? -32768 : 0));

                lock (_controllerLock)
                {
                    if (expectedGeneration.HasValue
                        && (_isReloading || expectedGeneration.Value != Interlocked.Read(ref _inputGeneration)))
                        return;

                    // Apex can stop reporting a static controller axis after keyboard or mouse input.
                    // Alternating by one unit keeps XInput movement active.
                    short dither = (short)((_macroCounter % 2 == 0) ? 0 : 1);
                    joyX = (short)(rawX - held.X * dither);
                    joyY = (short)(rawY - held.Y * dither);

                    shouldLog = forceRefresh || rawX != _lastLoggedJoyX || rawY != _lastLoggedJoyY;
                    if (shouldLog)
                    {
                        _lastLoggedJoyX = rawX;
                        _lastLoggedJoyY = rawY;
                    }

                    if (_strafeState != StrafeState.Idle && _config?.KeyboardOnlyStrafe == true)
                    {
                        joyX = joyY = 0;
                        if (InputTrace.IsCapturing) InputTrace.RecordKeyboardDirection(held);
                    }
                    else
                        SetMovementAxes(joyX, joyY);
                }
            }

            if (shouldLog)
                KeyLogger.Log($"VIRTUAL INPUTS: JoyX={joyX} (raw={rawX}), JoyY={joyY} (raw={rawY}) | WASD=[W:{held.Y > 0}, A:{held.X < 0}, S:{held.Y < 0}, D:{held.X > 0}] (forceRefresh={forceRefresh})");
        }

        private void SendScanCode(ScanCode scanCode, bool isDown, long? expectedGeneration = null)
        {
            lock (_scanCodeLock)
            {
                if (expectedGeneration.HasValue
                    && (_isReloading || expectedGeneration.Value != Interlocked.Read(ref _inputGeneration)))
                    return;

                if (_scanCodeStates.GetValueOrDefault(scanCode) == isDown) return;

                _scanCodeStates[scanCode] = isDown;

                uint flags = KEYEVENTF_SCANCODE
                    | (scanCode.IsExtended ? KEYEVENTF_EXTENDEDKEY : 0)
                    | (isDown ? 0 : (uint)KEYEVENTF_KEYUP);
                KeyboardHook.Send(0, scanCode.Code, flags);
                if (InputTrace.IsCapturing)
                    InputTrace.Record("Keyboard", $"{KeyHelper.GetScanCodeName(scanCode)} {(isDown ? "down" : "up")}");
            }

            KeyLogger.Log($"VIRTUAL KEYBOARD: {(isDown ? "DOWN" : "UP")} - SCAN: 0x{scanCode.Code:X2}{(scanCode.IsExtended ? " (extended)" : string.Empty)}");
        }

        private void SendVirtualKey(byte virtualKey, ScanCode scanCode, bool isDown, long? expectedGeneration = null)
        {
            lock (_lifecycleLock)
            {
                if (expectedGeneration.HasValue && expectedGeneration.Value != Interlocked.Read(ref _inputGeneration))
                    return;

                uint flags = isDown ? 0 : (uint)KEYEVENTF_KEYUP;
                KeyboardHook.Send(virtualKey, scanCode.Code, flags);
                if (InputTrace.IsCapturing)
                    InputTrace.Record("Keyboard", $"{KeyHelper.GetInputName(virtualKey)} {(isDown ? "down" : "up")}");
            }
        }

        private bool RunForGeneration(long generation, Action action)
        {
            lock (_lifecycleLock)
            {
                if (generation != Interlocked.Read(ref _inputGeneration) || _isReloading || !IsEnabled || IsBindingMode)
                    return false;

                action();
                return true;
            }
        }

        private void SetControllerButton(Xbox360Button button, bool isDown)
        {
            lock (_controllerLock)
                _vigemService.SetButton(button, isDown);
            if (InputTrace.IsCapturing)
                InputTrace.Record("Controller", $"{button} {(isDown ? "down" : "up")}");
        }

        private void SetMovementAxes(short x, short y)
        {
            _vigemService.SetLeftStick(x, y);
            if (InputTrace.IsCapturing)
                InputTrace.RecordStick(x, y);
        }

        private void ClearVirtualInputs(bool keepMovement = false)
        {
            lock (_lifecycleLock)
            {
                Interlocked.Increment(ref _inputGeneration);
                ClearVirtualInputsLocked(keepMovement);
            }
        }

        private void ClearVirtualInputsLocked(bool keepMovement)
        {
            _isJumpKeyPressed = false;
            _isSuperglideRunning = false;
            _isMantleJumpRunning = false;
            _strafeState = StrafeState.Idle;
            _isLootKeyPressed = false;
            _jumpState = false;
            _nextJumpToggleTicks = 0;
            if (!keepMovement)
            {
                lock (_stackLock)
                {
                    _horizontalStack.Clear();
                    _verticalStack.Clear();
                }
            }

            SendScanCode(_scanForward, false);
            SendScanCode(_scanBackward, false);
            SendScanCode(_scanLeft, false);
            SendScanCode(_scanRight, false);
            lock (_scanCodeLock)
            {
                _regularJumpDown = false;
                _techniqueJumpDown = false;
                SendScanCode(_scanJump, false);
            }
            SendScanCode(SCAN_E, false);

            lock (_controllerLock)
            {
                if (!keepMovement || IsBindingMode)
                    SetMovementAxes(0, 0);
                SetControllerButton(Xbox360Button.Up, false);
                SetControllerButton(Xbox360Button.Down, false);
                SetControllerButton(Xbox360Button.Left, false);
                SetControllerButton(Xbox360Button.Right, false);
                SetControllerButton(Xbox360Button.Guide, false);
            }
            if (_lootState) SendVirtualKey(VK_E, SCAN_E, false);
            if (_inspectState) SendVirtualKey(VK_N, SCAN_N, false);
            _lootState = false;
            _inspectState = false;
            _isInspectKeyPressed = false;
        }

        private void UpdateJumpSpam(long generation)
        {
            var config = _config;
            if (config?.IsJumpSpamEnabled != true || !_isJumpKeyPressed) return;

            RunForGeneration(generation, () =>
            {
                if (!_isJumpKeyPressed) return;

                int intervalMs = Math.Max(MappingConfig.MinimumAutoJumpIntervalMs, config.AutoJumpIntervalMs);
                long intervalTicks = Math.Max(1, Stopwatch.Frequency * intervalMs / 2000);
                long now = _loopTimer.ElapsedTicks;
                long nextToggle = _nextJumpToggleTicks == 0 ? now : _nextJumpToggleTicks;
                if (now < nextToggle) return;

                // Preserve the edge cadence even if one worker iteration runs late.
                long transitionsDue = 1 + (now - nextToggle) / intervalTicks;
                if ((transitionsDue & 1) != 0) _jumpState = !_jumpState;
                SetJumpOutput(_jumpState, generation);
                _nextJumpToggleTicks = nextToggle + transitionsDue * intervalTicks;
            });
        }

        private void MacroLoop()
        {
            long tapStrafeGeneration = -1;
            (long Generation, long DueTicks)? stickRestore = null;
            DirectionPulse pulse = default;
            while (_isRunning)
            {
                long iterationGeneration = Interlocked.Read(ref _inputGeneration);
                if (IsEnabled && !IsBindingMode && !_isReloading && _config != null)
                {
                    bool hasMovementKeys;
                    lock (_stackLock)
                    {
                        hasMovementKeys = _horizontalStack.Count > 0 || _verticalStack.Count > 0;
                    }

                    // A final iteration may still owe a key-up after a physical release.
                    if (!hasMovementKeys && tapStrafeGeneration != iterationGeneration &&
                        _strafeState != StrafeState.ReleasingKeyboard &&
                        !(_config.IsJumpSpamEnabled && _isJumpKeyPressed) &&
                        !_isLootKeyPressed && !_lootState && !_isInspectKeyPressed && !_inspectState)
                    {
                        _macroWake.WaitOne();
                        continue;
                    }

                    _macroCounter++;
                    UpdateJumpSpam(iterationGeneration);

                    var strafeState = _strafeState;
                    bool strafing = hasMovementKeys && strafeState == StrafeState.Active;
                    if (strafing || !hasMovementKeys || stickRestore?.Generation != iterationGeneration)
                        stickRestore = null;

                    if (strafing)
                    {
                        if (tapStrafeGeneration != iterationGeneration)
                        {
                            pulse = default;
                            tapStrafeGeneration = iterationGeneration;
                        }

                        StickDirection held;
                        int verticalCount, horizontalCount;
                        lock (_stackLock)
                        {
                            held = HeldDirectionLocked();
                            verticalCount = _verticalStack.Count;
                            horizontalCount = _horizontalStack.Count;
                        }

                        // Pulse only directions. Auto Jump owns repeats of the jump key.
                        SetTapStrafeDirections(pulse.Next(held), iterationGeneration);
                        if (_macroCounter % 100 == 0)
                            KeyLogger.Log($"STRAFE STATE: W={held.Y > 0} S={held.Y < 0} A={held.X < 0} D={held.X > 0} | vStack={verticalCount} hStack={horizontalCount}");
                    }
                    else if (tapStrafeGeneration == iterationGeneration || strafeState == StrafeState.ReleasingKeyboard)
                    {
                        tapStrafeGeneration = -1;
                        SetTapStrafeDirections(default, iterationGeneration);
                        if (strafeState == StrafeState.ReleasingKeyboard)
                        {
                            lock (_controllerLock)
                            {
                                if (_strafeState == StrafeState.ReleasingKeyboard &&
                                    iterationGeneration == Interlocked.Read(ref _inputGeneration))
                                    _strafeState = StrafeState.Idle;
                            }
                            // Re-read the keys even for a tap shorter than one worker tick.
                            UpdateMovementOutput(forceRefresh: true, expectedGeneration: iterationGeneration);
                        }
                        // Combined output needs a neutral edge after keyboard release.
                        else if (hasMovementKeys && RunForGeneration(iterationGeneration, () =>
                        {
                            lock (_controllerLock) SetMovementAxes(0, 0);
                        }))
                            stickRestore = (iterationGeneration, _loopTimer.ElapsedTicks + Stopwatch.Frequency / 100);
                        KeyLogger.Log("TAP STRAFE ENDED: All lurch keys released.");
                    }

                    // Suppress only periodic refreshes during the reset. Real key changes
                    // still update immediately, and restoration reads the live key stacks.
                    if (stickRestore is { } pending)
                    {
                        if (_loopTimer.ElapsedTicks >= pending.DueTicks)
                        {
                            stickRestore = null;
                            UpdateMovementOutput(forceRefresh: true, expectedGeneration: pending.Generation);
                        }
                    }
                    else if (_macroCounter % 5 == 0 && hasMovementKeys)
                    {
                        UpdateMovementOutput(expectedGeneration: iterationGeneration);
                    }

                    // Toggle fast loot every 15 ms for a 30 ms key cycle.
                    if (_macroCounter % 5 == 0)
                    {
                        if (_isLootKeyPressed)
                        {
                            RunForGeneration(iterationGeneration, () =>
                            {
                                if (_isMantleJumpRunning) return;
                                _lootState = !_lootState;
                                SendVirtualKey(VK_E, SCAN_E, _lootState, iterationGeneration);
                            });
                        }
                        else if (_lootState)
                        {
                            RunForGeneration(iterationGeneration, () =>
                            {
                                _lootState = false;
                                SendVirtualKey(VK_E, SCAN_E, false, iterationGeneration);
                            });
                        }

                    }

                    if (_isInspectKeyPressed)
                    {
                        long currentMs = _loopTimer.ElapsedMilliseconds;
                        int delayMs = Math.Max(MappingConfig.MinimumInspectDelayMs, _config.InspectDelayMs);
                        if (currentMs - _lastInspectToggleMs >= delayMs)
                        {
                            RunForGeneration(iterationGeneration, () =>
                            {
                                _lastInspectToggleMs = currentMs;
                                _inspectState = !_inspectState;
                                SendVirtualKey(VK_N, SCAN_N, _inspectState, iterationGeneration);
                            });
                        }
                    }
                    else if (_inspectState)
                    {
                        RunForGeneration(iterationGeneration, () =>
                        {
                            _inspectState = false;
                            SendVirtualKey(VK_N, SCAN_N, false, iterationGeneration);
                        });
                    }
                }

                else
                {
                    _macroWake.WaitOne();
                    continue;
                }

                if (_hrTimer != IntPtr.Zero && _hrTimer != new IntPtr(-1))
                {
                    // Negative due times are relative 100 ns units; -30000 is 3 ms.
                    long dueTime = -30000L;
                    if (SetWaitableTimer(_hrTimer, ref dueTime, 0, IntPtr.Zero, IntPtr.Zero, false) &&
                        WaitForSingleObject(_hrTimer, 10) == WAIT_OBJECT_0)
                        continue;
                }
                Thread.Sleep(3);
            }
        }

        public void Dispose()
        {
            _keyboardHook.KeyEvent -= HandleKeyEvent;
            _mouseHook.KeyEvent -= HandleKeyEvent;
            _isRunning = false;
            _macroWake.Set();
            _macroThread.Join();
            _macroWake.Dispose();
            ClearVirtualInputs();
            timeEndPeriod(1);
            if (_hrTimer != IntPtr.Zero && _hrTimer != new IntPtr(-1))
                CloseHandle(_hrTimer);
            _keyboardHook.Dispose();
            _mouseHook.Dispose();
            _vigemService.Dispose();
        }
    }
}
