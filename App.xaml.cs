using System.Windows;
using Rebind.Services;

namespace Rebind
{
    public partial class App : Application
    {
        internal static string DataDirectory { get; } = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Rebind");

        public static KeyMapperService? KeyMapper { get; private set; }

        public static ConfigManager? ConfigManager { get; private set; }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            var configManager = new ConfigManager();
            var keyboardHook = new KeyboardHook();
            var mouseHook = new MouseHook();
            var vigemService = new ViGEmService();

            ConfigManager = configManager;
            KeyMapper = new KeyMapperService(configManager, keyboardHook, mouseHook, vigemService);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            KeyMapper?.Dispose();
            KeyLogger.Shutdown();
            KeyMapper = null;
            ConfigManager = null;

            base.OnExit(e);
        }
    }
}
