using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Rebind.Views
{
    internal static class Konata
    {
        public static ImageSource Peace { get; } = Load("konata-peace.png");
        public static ImageSource Witch { get; } = Load("konata-witch.png");
        public static ImageSource Strawberry { get; } = Load("konata-strawberry.png");

        // A local override is optional. Each tab has its own embedded release portrait.
        private static ImageSource Load(string file)
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Artwork", file);
            if (File.Exists(path))
            {
                try
                {
                    using var stream = File.OpenRead(path);
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.StreamSource = stream;
                    image.EndInit();
                    image.Freeze();
                    return image;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                    NotSupportedException or FileFormatException or ArgumentException)
                {
                    // Fall back to this tab's packaged portrait if the override is unreadable.
                }
            }
            return new BitmapImage(new Uri($"pack://application:,,,/Assets/{file}"));
        }
    }
}
