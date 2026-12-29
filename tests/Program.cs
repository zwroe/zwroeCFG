using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Rebind.Core.Models;
using Rebind.Helpers;
using Rebind.Services;
using Rebind.Views;

namespace Rebind;

internal static class Program
{
    private static int _passed;
    private static readonly string ConfigFile = Path.Combine(App.DataDirectory, "mappingConfig.json");

    [STAThread]
    private static int Main(string[] args)
    {
        _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        try
        {
            var keyboard = new KeyboardHook();
            var mouse = new MouseHook();
            var pad = new ViGEmService();
            using (var mapper = new KeyMapperService(App.ConfigManager, keyboard, mouse, pad))
            {
                App.KeyMapper = mapper;
                var page = new MappingPageV2();
                if (args.Contains("--preview")) Preview.Render();
                TestLogRotation();
                TestVerifier();
                TestRotations();
                TestInterface(mapper);
                TestMovement(page, mapper, keyboard, mouse, pad);
                TestSettings(page);
                TestWorker(page, keyboard, pad);
                TestSpaceRelease(mapper, keyboard, pad);
                TestKeyboardOnly(page, mapper, keyboard, pad);
            }

            using (var restarted = new KeyMapperService(App.ConfigManager, keyboard, mouse, pad))
            {
                App.KeyMapper = restarted;
                var page = new MappingPageV2();
                Check(page.txtSuperglideFps.Text == "240" && page.btnForward.Content?.ToString() == "R",
                    "A fresh form reads the previous settings");
                Check(!keyboard.Press('W') && keyboard.Press('R') && pad.Y > 0,
                    "A fresh mapper uses the saved key");
                keyboard.Release('W');
                keyboard.Release('R');
            }

            KeyLogger.Log("shutdown check");
            KeyLogger.Shutdown();
            Check(File.ReadAllText(KeyLogger.LogPath).Contains("shutdown check"), "Pending log entries flush on exit");
            Console.WriteLine($"{_passed} checks passed.");
            File.Delete(KeyLogger.LogPath);
            Directory.Delete(Path.GetDirectoryName(KeyLogger.LogPath)!);
            File.Delete(ConfigFile);
            Directory.Delete(App.DataDirectory);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static void TestLogRotation()
    {
        string log = Path.Combine(App.DataDirectory, "rotation.log");
        string backup = Path.ChangeExtension(log, "previous.log");
        KeyLogger.AppendBatch(log, "abc\n", 8);
        KeyLogger.AppendBatch(log, "xyz\n", 8);
        Check(new FileInfo(log).Length == 8 && !File.Exists(backup), "A batch can exactly fill the log");
        KeyLogger.AppendBatch(log, "hello\n", 8);
        Check(File.ReadAllText(backup) == "abc\nxyz\n" && File.ReadAllText(log) == "hello\n",
            "Rotation saves the previous log and writes the new batch once");
        KeyLogger.AppendBatch(log, "é\n", 8);
        Check(File.ReadAllText(backup) == "hello\n" && File.ReadAllText(log) == "é\n",
            "Rotation counts UTF-8 bytes and replaces the previous backup");
        File.WriteAllText(log, "old line\nééé\ntail\n");
        KeyLogger.AppendBatch(log, "oversized line\nnew\n", 8);
        Check(File.ReadAllText(backup) == "tail\n" && File.ReadAllText(log) == "new\n",
            "Legacy logs and oversized batches retain only complete recent lines");
        File.Delete(log);
        File.Delete(backup);
    }

    private static void TestVerifier()
    {
        var config = new MappingConfig();
        string binds = """
            bind_US_standard "i" "+forward" 1
            bind_US_standard "k" "+backward" 0
            bind_US_standard "j" "+moveleft" 0
            bind_US_standard "l" "+moveright" 0
            bind_US_standard "y" "+jump" 1
            """;
        Check(SetupVerifier.Apex(binds, config).Status == "Pass", "Verifier accepts saved Apex binds");
        Check(SetupVerifier.Apex(binds, config with { TapStrafeJump = "P" }).Detail.Contains("Jump → P"),
            "Verifier names the missing custom jump bind");
        Check(SetupVerifier.Apex(binds.Replace("+moveleft", "+moveright"), config).Status == "Fix",
            "Verifier flags an incorrect directional bind");
        Check(SetupVerifier.Profile(ConfigFile, config with { LeftBumper = "R" }).Status == "Fix",
            "Verifier detects unsaved profile changes");
        var layout = """
            "controller_mappings" {
              "group" { "id" "1" "mode" "joystick_move" }
              "group" { "id" "2" "mode" "dpad" "inputs" {
                "dpad_north" { "activators" { "Full_Press" { "bindings" { "binding" "key_press I, , " } } } }
                "dpad_south" { "activators" { "Full_Press" { "bindings" { "binding" "key_press K, , " } } } }
                "dpad_west" { "activators" { "Full_Press" { "bindings" { "binding" "key_press J, , " } } } }
                "dpad_east" { "activators" { "Full_Press" { "bindings" { "binding" "key_press L, , " } } } }
              } }
              "preset" { "group_source_bindings" { "1" "joystick inactive" "2" "joystick active" } }
            }
            """;
        Check(SetupVerifier.Stick(layout, config).Status == "Pass", "Active joystick is resolved by group ID");
        Check(SetupVerifier.Stick(layout.Replace("key_press K", "key_press W"), config).Status == "Fix",
            "Wrong stick direction is flagged");
        Check(SetupVerifier.Stick(layout.Replace("joystick active", "joystick inactive"), config).Status != "Pass",
            "An inactive layout cannot pass");
        var missing = new List<SetupCheck>();
        SetupVerifier.VerifySteam(App.DataDirectory, 123, config, missing);
        Check(missing.Single().Status == "Check", "Missing Steam index requires manual verification");
        Check(SetupVerifier.Techniques(layout, config).Status == "Check", "Missing D-pad cannot pass");
        Check(SetupVerifier.Apex(binds, config, extras: true).Status == "Fix", "Missing utility bindings are flagged");
        var root = Directory.CreateTempSubdirectory("zwroe-verifier-");
        var index = root.CreateSubdirectory("steamapps/common/Steam Controller Configs/123/config");
        var workshop = root.CreateSubdirectory("steamapps/workshop/content/241100/456");
        var logs = root.CreateSubdirectory("logs");
        var selection = Path.Combine(index.FullName, "configset_controller_xbox360.vdf");
        var content = Path.Combine(workshop.FullName, "layout.bin");
        var log = Path.Combine(logs.FullName, "controller_ui.txt");
        File.WriteAllText(selection, "\"controller_config\" { \"1172470\" { \"workshop\" \"456\" } }");
        File.WriteAllText(content, layout);
        const string prefix = "Loaded Config for Local Selection Path for App ID 1172470, Controller 0: ";
        File.WriteAllText(log, prefix + content + "\n" + prefix + @"C:\other\789\layout.bin");
        var results = new List<SetupCheck>();
        SetupVerifier.VerifySteam(root.FullName, 123, config, results);
        Check(results.Last().Status == "Check", "A newer conflicting Steam load takes precedence");
        File.AppendAllText(log, "\n" + prefix + content);
        results.Clear();
        SetupVerifier.VerifySteam(root.FullName, 123, config, results);
        Check(results.Last().Status == "Pass" && results.All(r => !r.Detail.Contains(root.FullName)),
            "The loaded Workshop file matches without exposing its path");
        foreach (var file in new[] { selection, content, log }) File.Delete(file);
        foreach (var dir in root.GetDirectories("*", SearchOption.AllDirectories).OrderByDescending(d => d.FullName.Length))
            dir.Delete();
        root.Delete();
        Check(SetupVerifier.Run(config, false, false, false).Take(3).All(r => r.Status == "Fix"),
            "Unavailable driver, input hooks and disabled mapper are flagged");
    }

    private static void TestRotations()
    {
        StickDirection[] turn =
        {
            new(-1, 0), new(-1, -1), new(0, -1), new(1, -1),
            new(1, 0), new(1, 1), new(0, 1), new(-1, 1)
        };
        int[] durations =
        {
            62, 60, 15, 38, 65, 61, 8, 35,
            68, 62, 17, 44, 66, 58, 13, 23,
            77, 58, 10, 41, 58, 63, 12, 34
        };

        var timing = new RotationTiming();
        timing.Record(turn[^1], 0);
        int elapsed = 1;
        for (int i = 0; i < durations.Length; i++)
        {
            var held = turn[i % turn.Length];
            timing.Record(held, elapsed);
            timing.Record(held, elapsed + 2); // A repeated stick report must not restart the clock.
            elapsed += durations[i];
        }
        timing.Record(turn[0], elapsed);
        Check(timing.Averages == new RotationAverages(11, 14, 69, 63),
            "Three recorded rotations produce the four average single-direction hold times");

        timing = new RotationTiming();
        timing.Record(turn[0], 0);
        timing.Record(turn[1], 100);
        timing.Record(turn[2], 120);
        timing.Record(turn[1], 140);
        timing.Record(turn[0], 150);
        timing.Record(default, 165);
        Check(timing.Averages == default, "Partial turns, reversals and neutral releases are excluded");
        timing.Record(turn[3], 200);
        timing.Record(turn[2], 215);
        timing.Record(turn[1], 225);
        Check(timing.Averages.Back == 10, "Reverse rotations are also measured");

        var pulse = new DirectionPulse();
        bool[] pattern = Enumerable.Range(0, 10).Select(_ => pulse.Next(turn[1]) != default).ToArray();
        Check(pattern.SequenceEqual(new[] { true, true, true, false, false, true, true, true, false, false }),
            "Steady holds keep the three-on, two-off cadence");
        for (int offset = 0; offset < 5; offset++)
        {
            pulse = default;
            for (int i = 0; i < offset; i++) pulse.Next(turn[^1]);
            // Replay at 4 ms per worker sample, including the shortest 8 ms forward hold.
            int tick = 0;
            elapsed = 0;
            for (int i = 0; i < durations.Length; i++)
            {
                var held = turn[i % turn.Length];
                if (pulse.Next(held) != held)
                    throw new InvalidOperationException($"Missed change {i} at phase {offset}");
                tick += 4;
                elapsed += durations[i];
                for (; tick < elapsed; tick += 4) pulse.Next(held);
            }
            Check(pulse.Next(default) == default && pulse.Next(turn[0]) == turn[0],
                $"All 24 turns start on their first sampled tick and release cleanly at phase {offset}");
        }
    }

    private static void TestInterface(KeyMapperService mapper)
    {
        var targets = new List<string>();
        var page = new MappingPageV2(targets.Add);
        var portraits = new List<byte[]>();
        foreach (var (tab, panel) in new[] { (page.MovementTab, page.MovementPanel),
            (page.TechniquesTab, page.TechniquesPanel), (page.UtilitiesTab, page.UtilitiesPanel),
            (page.SystemTab, page.SystemPanel) })
        {
            tab.IsChecked = true;
            page.UpdateLayout();
            Check(panel.Visibility == Visibility.Visible &&
                new[] {page.MovementPanel, page.TechniquesPanel, page.UtilitiesPanel, page.SystemPanel}
                    .Count(p => p.Visibility == Visibility.Visible) == 1, $"{tab.Content} selects one section");
            // Compare pixels instead of object references. The old fallback loaded four
            // different BitmapImage instances of the same mascot when Artwork was absent.
            var bitmap = (BitmapSource)page.SidebarPortrait.Source;
            int stride = (bitmap.PixelWidth * bitmap.Format.BitsPerPixel + 7) / 8;
            var pixels = new byte[stride * bitmap.PixelHeight];
            bitmap.CopyPixels(pixels, stride, 0);
            Check(pixels.Length > 0 && portraits.All(previous => !previous.SequenceEqual(pixels)),
                $"{tab.Content} displays a distinct sidebar portrait");
            portraits.Add(pixels);
        }
        foreach (var button in new[] {page.GitHubLink, page.WebsiteLink, page.DiscordLink, page.btnViewLog})
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(targets.SequenceEqual(new[] { "https://github.com/zwroe/zwroeCFG", "https://zwroe.site",
            "https://discord.gg/KMS8uFhqwV", KeyLogger.LogPath }), "Community links and movement log target the right destinations");
        foreach (var key in new[] {page.btnForward, page.btnLeft, page.btnBackward, page.btnRight, page.btnJump,
            page.btnToggle, page.btnDPadUp, page.btnDPadDown, page.btnDPadRight, page.btnInspect, page.btnTapStrafeKey})
        {
            object previous = key.Content;
            key.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            bool capturing = mapper.IsBindingMode;
            page.CancelBind();
            Check(capturing && !mapper.IsBindingMode && key.Content == previous, $"{key.Name} can start and cancel capture");
        }
        var input = new InputTestWindow(mapper.InputTrace);
        input.CaptureButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(mapper.InputTrace.IsCapturing && !input.CopyButton.IsEnabled, "Input test starts with an empty trace");
        mapper.InputTrace.Record("Input", "W down");
        mapper.InputTrace.RecordStick(-32768, 32767);
        mapper.InputTrace.RecordStick(0, 32767);
        Thread.Sleep(2);
        mapper.InputTrace.RecordStick(0, 32766);
        mapper.InputTrace.RecordStick(32767, 32767);
        input.CaptureButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!mapper.InputTrace.IsCapturing && input.CopyButton.IsEnabled &&
            input.TraceText.Text.Contains("W down"), "Stopping capture displays the recorded events");
        Check(mapper.InputTrace.RotationAverages.Forward > 0 && mapper.InputTrace.Snapshot().Length == 4,
            "Capture measures direction changes and ignores stick refreshes");
        input.ShowRotationTiming(new RotationAverages(11, 14, 69, 63));
        Check(input.RotationHint.Text.Contains($"{5.28:0.0}×") && input.RotationBars.Items.Count == 4,
            "Timing display compares sideways and forward/back holds");
        input.CaptureButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(input.TraceText.Text.Length == 0 && !input.CopyButton.IsEnabled, "New capture clears the previous trace");
        Check(mapper.InputTrace.RotationAverages == default && !input.RotationHint.Text.Contains('×'),
            "New capture clears rotation measurements");
        input.Close();
        Check(!mapper.InputTrace.IsCapturing, "Closing the test stops capture");
    }

    private static void TestMovement(MappingPageV2 page, KeyMapperService mapper,
        KeyboardHook keyboard, MouseHook mouse, ViGEmService pad)
    {
        keyboard.Press('W');
        int reports = pad.Reports;
        Check(SpinWait.SpinUntil(() => pad.Reports > reports, 1000), "Movement wakes the idle worker");
        int neutral = pad.NeutralY;
        Save(page);
        page.txtAutoJumpIntervalMs.Text = "42";
        Save(page);
        Check(pad.Y > 0 && pad.NeutralY == neutral, "Saving never centers a held direction");
        keyboard.Press('W');
        keyboard.Press('A');
        keyboard.Press('D');
        page.togJump.IsChecked = true;
        Save(page);
        Check(pad.X > 0 && pad.Y > 0, "Last pressed wins across settings changes");
        keyboard.Release('D');
        Check(pad.X < 0 && pad.Y > 0, "Releasing D restores held A");
        keyboard.Release('A');
        keyboard.Release('W');
        Check(pad.X == 0 && pad.Y == 0, "A repeated press needs only one release");

        keyboard.Press('S');
        keyboard.Press('W');
        mapper.IsBindingMode = true;
        Check(pad.Y == 0, "Binding pauses movement");
        keyboard.Release('W');
        mapper.IsBindingMode = false;
        Check(pad.Y < 0, "Release during binding removes the original hold");
        keyboard.Release('S');

        keyboard.Press('W');
        keyboard.Press('A');
        page.btnForward.Content = "R";
        Save(page);
        Check(pad.Y == 0 && pad.X < 0, "Rebinding drops only the changed direction");
        keyboard.Release('W');
        keyboard.Release('A');
        keyboard.Press('R');
        for (int i = 0; i < 2; i++)
        {
            keyboard.Press(0x2D);
            keyboard.Release(0x2D);
        }
        keyboard.Press('R');
        Check(mapper.IsEnabled && pad.Y == 0, "Re-enabling cannot replay an old hold");
        keyboard.Release('R');

        page.btnLeft.Content = "Mouse4";
        Save(page);
        mouse.Press(KeyHelper.VK_XBUTTON1);
        page.txtInspectDelayMs.Text = "17";
        Save(page);
        Check(pad.X < 0, "A mouse hold survives saving");
        mouse.Release(KeyHelper.VK_XBUTTON1);
        Check(pad.X == 0, "Mouse release still centers the axis");

        var saved = App.ConfigManager.LoadConfig();
        for (int i = 0; i < 200; i++)
        {
            keyboard.Press('R');
            keyboard.Press('S');
            mapper.ApplyConfig(saved with { IsJumpSpamEnabled = (i & 1) != 0 });
            keyboard.Release('S');
            if (pad.Y <= 0) throw new InvalidOperationException($"Lost forward hold on reload {i}");
            keyboard.Release('R');
            if (pad.Y != 0) throw new InvalidOperationException($"Stuck movement on reload {i}");
        }
        Check(pad.X == 0 && pad.Y == 0, "200 rapid settings changes preserve and release movement");
    }

    private static void TestSettings(MappingPageV2 page)
    {
        page.togMantleTiming.IsChecked = true;
        Save(page);
        string original = File.ReadAllText(ConfigFile);
        foreach (var (field, invalid) in new (TextBox, string)[]
        {
            (page.txtAutoJumpIntervalMs, "5"), (page.txtMantleJumpFps, "29"),
            (page.txtSuperglideFps, "0"), (page.txtInspectDelayMs, "4"),
            (page.txtInspectDelayMs, ""), (page.txtSuperglideFps, "abc"),
            (page.txtAutoJumpIntervalMs, "999999999999")
        })
        {
            string previous = field.Text;
            field.Text = invalid;
            Save(page);
            Check(page.StatusText.Text != "Config saved" && field.Tag as string == "Invalid" &&
                File.ReadAllText(ConfigFile) == original, $"{field.Name} rejects '{invalid}' without writing");
            field.Text = previous;
        }
        Check(!App.ConfigManager.TrySaveConfig(new MappingConfig { InspectDelayMs = -1 }, out _),
            "Storage rejects invalid timing values");

        page.txtMantleJumpFps.Text = "0";
        page.togMantleTiming.IsChecked = false;
        page.togMantleTiming.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(page.txtMantleJumpFps.Text == "144" && !App.ConfigManager.LoadConfig().UseAppMantleJumpTiming,
            "Disabling the override recovers an invalid FPS edit");
        original = File.ReadAllText(ConfigFile);

        page.txtSuperglideFps.Text = "48";
        page.txtSuperglideFps.Text = "480";
        Check(File.ReadAllText(ConfigFile) == original, "Intermediate edits stay in the form");
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
        Check(App.ConfigManager.LoadConfig().SuperglideFps == 480, "Autosave commits the final edit");

        page.txtSuperglideFps.Text = "240";
        page.FlushPendingEdits();
        Check(App.ConfigManager.LoadConfig().SuperglideFps == 240, "Pending edit flushes on close");
        using (File.Open(ConfigFile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            page.txtInspectDelayMs.Text = "16";
            Save(page);
            Check(page.StatusText.Text == "Save failed", "Write failure is visible");
        }
        Save(page);
        Check(page.StatusText.Text == "Config saved" && App.ConfigManager.LoadConfig().InspectDelayMs == 16,
            "Retry after a failed save");
    }

    private static void TestWorker(MappingPageV2 page, KeyboardHook keyboard, ViGEmService pad)
    {
        foreach (var (key, scan) in new (int, byte)[] { ('B', 0x12), ('G', 0x31), (0x20, KeyHelper.GetScanCode("Y", default).Code) })
        {
            keyboard.Press(key);
            Check(KeyboardHook.WaitForDown(scan), $"Output for key {key} starts");
            keyboard.Release(key);
            Thread.Sleep(70);
            Check(!KeyboardHook.Output[scan], $"Output for key {key} is released");
        }
        page.togStrafe.IsChecked = true;
        Save(page);
        keyboard.Press('R');
        keyboard.Press(0x20);
        byte forward = KeyHelper.GetScanCode("I", default).Code;
        Check(KeyboardHook.WaitForDown(forward),
            "Tap strafe wakes");
        int neutral = pad.NeutralY;
        keyboard.Release(0x20);
        Check(SpinWait.SpinUntil(() => pad.NeutralY == neutral + 1 && pad.Y > 0, 1000) &&
            !KeyboardHook.Output[forward], "Ending tap strafe re-engages a rebound forward key");
        keyboard.Release('R');
        Thread.Sleep(80);
        Check(!KeyboardHook.Output.Values.Any(held => held) && pad.Y == 0, "All outputs release before idle");
    }

    private static void TestSpaceRelease(KeyMapperService mapper, KeyboardHook keyboard, ViGEmService pad)
    {
        var settings = new MappingConfig
        {
            IsStrafeEnabled = true, IsJumpSpamEnabled = true, AutoJumpIntervalMs = 10
        };
        mapper.ApplyConfig(settings);
        byte forward = KeyHelper.GetScanCode("I", default).Code;
        int ReleaseSpace()
        {
            keyboard.Press(0x20);
            if (!KeyboardHook.WaitForDown(forward))
                throw new InvalidOperationException("No forward output while holding Space");
            int neutral = pad.NeutralY;
            keyboard.Release(0x20);
            if (!SpinWait.SpinUntil(() => pad.NeutralY > neutral, 1000))
                throw new InvalidOperationException("Space release never centered the stick");
            return neutral;
        }

        pad.StickReports.Clear();
        keyboard.Press('W');
        for (int i = 0; i < 5; i++)
        {
            int before = ReleaseSpace();
            if (!SpinWait.SpinUntil(() => pad.Y > 0, 1000) || pad.NeutralY != before + 1 ||
                KeyboardHook.Output.Values.Any(held => held))
                throw new InvalidOperationException($"Lost held W after Space release {i + 1}");
        }
        Check(pad.X == 0 && pad.Y > 0, "One W press survives five Space releases with auto jump");
        // Check at the device boundary, independently of the UI's bounded, deduplicated trace.
        var reports = pad.StickReports.ToArray();
        var releases = reports.Zip(reports.Skip(1))
            .Where(pair => pair.First.Y == 0 && pair.Second.Y > 0).ToArray();
        Check(releases.Length == 5 && releases.All(pair =>
            pair.Second.Ticks - pair.First.Ticks >= System.Diagnostics.Stopwatch.Frequency / 100),
            "Periodic refresh never cuts short the 10 ms neutral window");

        ReleaseSpace();
        keyboard.Press(0x20);
        Check(pad.Y > 0 && KeyboardHook.WaitForDown(forward),
            "Pressing Space again during recovery immediately restores W and restarts tap strafe");
        int beforeRelease = pad.NeutralY;
        keyboard.Release(0x20);
        Check(SpinWait.SpinUntil(() => pad.NeutralY > beforeRelease && pad.Y > 0 && !KeyboardHook.Output[forward], 1000),
            "Releasing Space again returns control to the stick");

        keyboard.Press('D');
        ReleaseSpace();
        Check(SpinWait.SpinUntil(() => pad.X > 0 && pad.Y > 0, 1000),
            "Space release restores both axes of a held diagonal");

        ReleaseSpace();
        keyboard.Release('W');
        bool changed = pad.X > 0 && pad.Y == 0;
        Thread.Sleep(45);
        Check(changed && pad.X > 0 && pad.Y == 0,
            "Releasing W during recovery immediately leaves D and cannot replay W");
        keyboard.Release('D');

        keyboard.Press('W');
        ReleaseSpace();
        keyboard.Release('W');
        Thread.Sleep(45);
        Check(pad.X == 0 && pad.Y == 0, "Releasing all keys during recovery leaves the stick centered");

        keyboard.Press('W');
        ReleaseSpace();
        for (int i = 0; i < 2; i++)
        {
            keyboard.Press(0x2D);
            keyboard.Release(0x2D);
        }
        Thread.Sleep(45);
        Check(mapper.IsEnabled && pad.X == 0 && pad.Y == 0,
            "Disabling and re-enabling during recovery cannot replay an old W hold");
        keyboard.Release('W');

        mapper.ApplyConfig(settings with { IsStrafeEnabled = false });
        keyboard.Press('W');
        int neutral = pad.NeutralY;
        keyboard.Press(0x20);
        Thread.Sleep(30);
        keyboard.Release(0x20);
        Thread.Sleep(45);
        Check(pad.NeutralY == neutral && pad.Y > 0, "Jump alone never centers held movement");
        keyboard.Release('W');
    }

    private static void TestKeyboardOnly(MappingPageV2 page, KeyMapperService mapper,
        KeyboardHook keyboard, ViGEmService pad)
    {
        Check(page.togKeyboardOnly.IsChecked == false, "Existing profiles keep combined output");
        page.togKeyboardOnly.IsChecked = true;
        page.togKeyboardOnly.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(App.ConfigManager.LoadConfig().KeyboardOnlyStrafe &&
            new MappingPageV2().togKeyboardOnly.IsChecked == true, "Keyboard only saves and reloads");

        var options = new MappingConfig
        {
            IsStrafeEnabled = true, KeyboardOnlyStrafe = true, IsJumpSpamEnabled = true, AutoJumpIntervalMs = 10
        };
        mapper.ApplyConfig(options);
        byte forward = KeyHelper.GetScanCode("I", default).Code;
        byte right = KeyHelper.GetScanCode("L", default).Code;
        bool Down(byte scan) => KeyboardHook.Output.TryGetValue(scan, out bool down) && down;
        keyboard.Press('W');
        Check(pad.Y > 0, "Keyboard only preserves normal walking before activation");
        mapper.InputTrace.Start();
        keyboard.Press(0x20);
        Check(pad.X == 0 && pad.Y == 0 && KeyboardHook.WaitForDown(forward),
            "Space centers the stick and the keyboard supplies forward");
        keyboard.Press('A');
        keyboard.Release('A');
        Thread.Sleep(5);
        keyboard.Press('D');
        Check(KeyboardHook.WaitForDown(forward, right),
            "Keyboard only carries both components of a diagonal");
        Thread.Sleep(50);
        mapper.InputTrace.Stop();
        // A normal walking refresh can arrive between starting capture and pressing Space.
        var stick = mapper.InputTrace.Snapshot().Where(e => e.Channel == "Controller")
            .SkipWhile(e => e.Detail != "Left stick X=0 Y=0").ToArray();
        Check(stick.Length == 1 && stick[0].Detail == "Left stick X=0 Y=0" && pad.X == 0 && pad.Y == 0,
            "Physical turns and refreshes never re-engage the Steam stick during keyboard strafe");
        Check(mapper.InputTrace.RotationAverages.Forward > 0, "Keyboard-only turns still populate rotation timing");
        keyboard.Release(0x20);
        Check(SpinWait.SpinUntil(() => pad.X > 0 && pad.Y > 0, 1000) && !Down(forward) && !Down(right),
            "Releasing Space hands the current diagonal back to the stick after keyboard release");
        keyboard.Release('D');
        int overlap = 0;
        pad.OnStickReport = (x, y) =>
        {
            if ((x != 0 || y != 0) && (Down(forward) || Down(right)))
                Interlocked.Increment(ref overlap);
        };
        for (int i = 0; i < 12; i++)
        {
            keyboard.Press(0x20);
            if (i % 2 == 0 && !KeyboardHook.WaitForDown(forward))
                throw new InvalidOperationException("Forward failed during rapid Space test");
            keyboard.Release(0x20);
            keyboard.Press('D');
            if (!SpinWait.SpinUntil(() => pad.X > 0 && pad.Y > 0, 1000))
                throw new InvalidOperationException("Stick failed to resume the new diagonal");
            keyboard.Release('D');
        }
        pad.OnStickReport = null;
        Check(overlap == 0 && pad.Y > 0, "Rapid Space releases and turns never overlap keyboard and stick output");
        keyboard.Release('W');

        mapper.ApplyConfig(options with { TapStrafeKey = "F", IsStrafeToggleMode = true });
        keyboard.Press('F');
        keyboard.Release('F');
        keyboard.Press('W');
        Check(KeyboardHook.WaitForDown(forward) && pad.Y == 0,
            "A separate toggle can start before the first direction");
        keyboard.Release('W');
        Check(SpinWait.SpinUntil(() => !Down(forward), 1000) && pad.Y == 0, "No direction leaves both outputs idle");
        keyboard.Press('W');
        Check(KeyboardHook.WaitForDown(forward) && pad.Y == 0, "Toggle stays isolated across a pause");
        keyboard.Press('F');
        keyboard.Release('F');
        Check(SpinWait.SpinUntil(() => pad.Y > 0 && !Down(forward), 1000), "Toggle off restores held W");
        keyboard.Release('W');

        mapper.ApplyConfig(options);
        keyboard.Press(0x20);
        keyboard.Press('W');
        Check(KeyboardHook.WaitForDown(forward) && pad.Y == 0, "Hold mode also works with Space first");
        mapper.ApplyConfig(options with { KeyboardOnlyStrafe = false });
        Check(pad.Y > 0 && !Down(forward), "Changing output mode restores held movement and clears keyboard output");
        keyboard.Release(0x20);
        keyboard.Release('W');
    }

    private static void Save(MappingPageV2 page) =>
        page.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        Console.WriteLine($"PASS {name}");
        _passed++;
    }
}
