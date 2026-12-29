using Microsoft.Win32;
using Rebind.Core.Models;
using Rebind.Helpers;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Rebind.Services;

internal record SetupCheck(string Name, string Status, string Detail);

internal static class SetupVerifier
{
    internal const string Pass = "Pass", Fix = "Fix", Review = "Check";
    private const string Layout = "Open Apex in Steam, enable Steam Input, apply the zwroe layout and reopen the layout to confirm it saved.";

    internal static List<SetupCheck> Run(MappingConfig config, bool connected, bool hooks, bool enabled)
    {
        var results = new List<SetupCheck>();
        void Check(string name, Func<SetupCheck> read)
        {
            try { results.Add(read()); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException
                or InvalidDataException or ArgumentException or JsonException or RegexMatchTimeoutException)
            {
                results.Add(new(name, Review, "Could not read the local settings. Check file access and run again."));
            }
        }

        Check("ViGEmBus", () =>
        {
            if (connected) return new("ViGEmBus", Pass, "Virtual Xbox controller connected at startup.");
            using var service = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\ViGEmBus");
            return new("ViGEmBus", Fix, service == null
                ? "Driver not found. Install ViGEmBus, restart Windows and reopen zwroeCFG."
                : "Driver registered, but the controller did not connect. Restart zwroeCFG or repair ViGEmBus.");
        });
        results.Add(new("Input hooks", hooks ? Pass : Fix, hooks ? "Keyboard and mouse hooks installed."
            : "A hook failed. Restart zwroeCFG and check for other remappers."));
        results.Add(new("Remapping", enabled ? Pass : Fix, enabled ? "Remapping enabled."
            : connected ? "Press your toggle shortcut to enable remapping." : "Restore the controller connection first."));
        Check("Saved profile", () => Profile(Path.Combine(App.DataDirectory, "mappingConfig.json"), config));
        Check("Steam Input", () =>
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            using var active = key?.OpenSubKey("ActiveProcess");
            if (key?.GetValue("SteamPath") is not string root ||
                active?.GetValue("ActiveUser") is not int user || user == 0)
                return new("Steam Input", Review, "Open Steam and sign in to the account you use for Apex.");
            VerifySteam(root, unchecked((uint)user), config, results);
            return new("Steam account", Pass, "Active Steam profile found.");
        });
        Check("Apex binds", () =>
        {
            using var folders = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
            var saved = folders?.GetValue("{4C5C32FF-BB9D-43B0-B5B4-2D72E54EAAA4}") as string ??
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Saved Games");
            var file = Path.Combine(saved, "Respawn", "Apex", "local", "settings.cfg");
            if (!File.Exists(file)) return new("Apex binds", Review, "No Apex settings.cfg found in Saved Games. Launch Apex, save your binds and exit.");
            var text = Read(file);
            results.Add(Apex(text, config));
            return Apex(text, config, extras: true);
        });
        return results;
    }

    private static string Read(string file)
    {
        using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > 8_388_608) throw new InvalidDataException();
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    internal static SetupCheck Profile(string file, MappingConfig config)
    {
        if (!File.Exists(file)) return new("Saved profile", Fix, "No saved profile. Click Save config, then run again.");
        MappingConfig? saved;
        try { saved = JsonSerializer.Deserialize<MappingConfig>(Read(file)); }
        catch (JsonException) { return new("Saved profile", Fix, "Invalid configuration file. Review your settings and click Save config."); }
        if (saved != config)
            return new("Saved profile", Fix, "Saved settings differ or are missing. Check the form, save and run again.");
        var keys = new[] { config.JoystickYPositive, config.JoystickYNegative, config.JoystickXNegative,
            config.JoystickXPositive, config.LeftBumper, config.ToggleShortcut }.Select(k => KeyHelper.GetVirtualKeyCode(k ?? "")).ToArray();
        if (keys.Any(k => k <= 0) || keys.Distinct().Count() != keys.Length)
            return new("Saved profile", Fix, "Assign separate valid keys to each direction, jump and the app toggle.");
        int trigger = KeyHelper.GetVirtualKeyCode(config.TapStrafeKey ?? "");
        if (config.IsStrafeEnabled && (trigger <= 0 || (trigger != keys[4] && keys.Contains(trigger))))
            return new("Saved profile", Fix, "Choose a valid tap strafe key separate from movement and the app toggle. Jump can share it.");
        return new("Saved profile", Pass, "Saved settings match the loaded profile.");
    }

    private static string[] Outputs(MappingConfig c) => new[] { c.TapStrafeForward, c.TapStrafeBackward,
        c.TapStrafeLeft, c.TapStrafeRight, c.TapStrafeJump }.Select(k => k?.Trim().ToUpperInvariant() ?? "").ToArray();

    internal static SetupCheck Apex(string text, MappingConfig config, bool extras = false)
    {
        var keys = extras ? new[] { "E", "N", "LCTRL" } : Outputs(config);
        if (keys.Any(k => !Regex.IsMatch(k, @"^[A-Z0-9_]{1,18}$")))
            return new("Apex binds", Review, "Check custom output key names manually.");
        var actions = extras ? new[] { "+use", "weapon_inspect", "+duck" } :
            new[] { "+forward", "+backward", "+moveleft", "+moveright", "+jump" };
        var names = extras ? new[] { "Interact", "Inspect", "Hold crouch" } :
            new[] { "Forward", "Back", "Left", "Right", "Jump" };
        var title = extras ? "Apex utility binds" : "Apex movement binds";
        var bindings = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Regex.Matches(text, @"(?im)^[ \t]*bind(?:_US_standard)?[ \t]+""([^""]+)""[ \t]+""([^""]*)"""))
            bindings[m.Groups[1].Value] = m.Groups[2].Value;
        if (bindings.Count == 0) return new(title, Review, "No readable keyboard binds. Save in Apex and check again.");
        var missing = Enumerable.Range(0, keys.Length).Where(i =>
            !(bindings.GetValueOrDefault(keys[i]) ?? "").Split(';', StringSplitOptions.TrimEntries)
                .Contains(actions[i], StringComparer.OrdinalIgnoreCase))
            .Select(i => $"{names[i]} → {keys[i]}").ToArray();
        return missing.Length > 0 ? new(title, Fix, "Set in Apex Keyboard/Mouse settings: " + string.Join(", ", missing))
            : new(title, Pass, extras ? "Interact, inspect and hold crouch match." :
                $"Movement {string.Join("/", keys.Take(4))} and jump {keys[4]} match.");
    }

    internal static void VerifySteam(string root, uint user, MappingConfig config, List<SetupCheck> results)
    {
        var file = Path.Combine(root, "steamapps", "common", "Steam Controller Configs", user.ToString(), "config", "configset_controller_xbox360.vdf");
        if (!File.Exists(file))
        {
            results.Add(new("Saved layout", Review, "No Xbox 360 layout index found for this account. " + Layout));
            return;
        }
        var index = Vdf.Parse(Read(file)).Child("controller_config");
        var apex = index?.Child("1172470");
        var id = apex?.Value("workshop");
        if (id == null || !Regex.IsMatch(id, @"^[0-9]{1,20}$"))
        {
            results.Add(new("Saved layout", index != null && apex == null ? Fix : Review,
                apex == null ? "No saved Apex selection found. " + Layout : "Custom Steam layout. Check the left stick bindings manually."));
            return;
        }
        results.Add(new("Saved layout", Pass, "Apex has a saved Xbox 360 Workshop selection."));
        var folder = Path.Combine(root, "steamapps", "workshop", "content", "241100", id);
        var candidates = Directory.Exists(folder) ? Directory.GetFiles(folder).Where(p =>
            p.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".vdf", StringComparison.OrdinalIgnoreCase)).ToArray() : [];
        if (candidates.Length == 1)
        {
            var text = Read(candidates[0]);
            results.Add(Stick(text, config));
            results.Add(Techniques(text, config));
        }
        else results.Add(new("Stick layout", Review, "Could not identify a unique local Workshop file. " + Layout));

        var log = Path.Combine(root, "logs", "controller_ui.txt");
        var last = File.Exists(log) ? Read(log).Split('\n').LastOrDefault(l =>
            l.Contains("Loaded Config for Local Selection Path for App ID 1172470, Controller 0:")) : null;
        bool match = last != null && candidates.Length == 1 &&
            last.TrimEnd().Replace('/', '\\').EndsWith(@"\" + id + @"\" + Path.GetFileName(candidates[0]), StringComparison.OrdinalIgnoreCase);
        results.Add(new("Last Steam load", match ? Pass : Review, match
            ? "Last recorded Apex controller 0 layout matches the saved file."
            : "No matching load confirmed. Launch Apex through Steam with zwroeCFG open, then recheck."));
    }

    private static Vdf? ActiveGroup(string text, string source)
    {
        var map = Vdf.Parse(text).Child("controller_mappings");
        var links = map?.Child("preset")?.Child("group_source_bindings");
        var active = map?.Children.Where(g => g.Key == "group" && g.Value("id") is string id &&
            links?.Value(id) == source + " active").ToArray();
        return active?.Length == 1 ? active[0] : null;
    }

    internal static SetupCheck Techniques(string text, MappingConfig config)
    {
        var pad = ActiveGroup(text, "dpad")?.Child("inputs");
        if (pad == null) return new("Technique buttons", Review, "Cannot identify the active D-pad. " + Layout);
        bool Has(string side, string key) => pad.Child("dpad_" + side)?.Child("activators")?.Children
            .SelectMany(a => a.Child("bindings")?.Children ?? [])
            .Any(b => b.Key == "binding" && string.Equals(b.Text?.Split(',')[0].Trim(), "key_press " + key,
                StringComparison.OrdinalIgnoreCase)) == true;
        var keys = Outputs(config);
        if (!Has("south", "LEFT_CONTROL") || (!config.UseAppMantleJumpTiming &&
            !new[] { keys[0], keys[1], "E", keys[4] }.All(key => Has("north", key))))
            return new("Technique buttons", Fix, "D-pad outputs differ from the required bindings. " + Layout);
        return new("Technique buttons", Pass, config.UseAppMantleJumpTiming ?
            "D-pad crouch found. The app handles mantle timing." : "D-pad crouch and mantle keys found.");
    }

    internal static SetupCheck Stick(string text, MappingConfig config)
    {
        var group = ActiveGroup(text, "joystick");
        if (group == null) return new("Stick layout", Review, "Cannot identify the active left stick. " + Layout);
        var keys = Outputs(config);
        string[] dirs = ["north", "south", "west", "east"];
        for (int i = 0; i < dirs.Length; i++)
        {
            var bindings = group.Child("inputs")?.Child("dpad_" + dirs[i])?.Child("activators")?
                .Child("Full_Press")?.Child("bindings");
            if (group.Value("mode") != "dpad" || bindings?.Children.Count != 1 ||
                !string.Equals(bindings.Value("binding")?.Split(',')[0].Trim(), "key_press " + keys[i], StringComparison.OrdinalIgnoreCase))
                return new("Stick layout", Fix, "Active stick bindings differ from zwroeCFG. " + Layout);
        }
        return new("Stick layout", Pass, "All four active stick directions match the movement output keys.");
    }

    // Preserve repeated group entries and ignore inactive groups when resolving the default preset.
    private sealed record Vdf(string Key, string? Text = null)
    {
        public List<Vdf> Children { get; } = new();
        public Vdf? Child(string key) => Children.FirstOrDefault(c => c.Key == key);
        public string? Value(string key) => Child(key)?.Text;
        public static Vdf Parse(string content)
        {
            var root = new Vdf("");
            var stack = new Stack<Vdf>();
            stack.Push(root);
            string? key = null;
            foreach (Match m in Regex.Matches(content, @"//[^\r\n]*|""((?:\\.|[^""\\])*)""|[{}]", RegexOptions.None, TimeSpan.FromSeconds(1)))
            {
                if (m.Value.StartsWith("//")) continue;
                if (m.Value == "}")
                {
                    if (key != null || stack.Count <= 1) throw new InvalidDataException();
                    stack.Pop();
                }
                else if (m.Value == "{")
                {
                    var group = new Vdf(key ?? throw new InvalidDataException());
                    stack.Peek().Children.Add(group);
                    stack.Push(group);
                    key = null;
                }
                else if (key == null) key = m.Groups[1].Value;
                else
                {
                    stack.Peek().Children.Add(new Vdf(key, m.Groups[1].Value));
                    key = null;
                }
            }
            if (stack.Count != 1 || key != null) throw new InvalidDataException();
            return root;
        }
    }
}
